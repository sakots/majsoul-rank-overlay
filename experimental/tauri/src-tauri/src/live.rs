use std::{
    borrow::Cow,
    ffi::OsString,
    path::{Path, PathBuf},
    sync::{
        Arc, Mutex, MutexGuard,
        atomic::{AtomicBool, Ordering},
        mpsc::{Receiver, SyncSender, sync_channel},
    },
    thread,
    time::{Duration, Instant},
};

use image::{ImageFormat, RgbImage};
use majsoul_recognition::{LiveReading, MatchMode, Recognizer, output::ObsOutput};

const SAMPLE_INTERVAL: Duration = Duration::from_millis(900);
pub const CAPTURE_CLOSED: &str = "キャプチャ対象が閉じました。";

struct Sample {
    rgb: RgbImage,
    timestamp: Duration,
}

pub struct Sampler {
    frames: SyncSender<Sample>,
    recycled: Receiver<Vec<u8>>,
    started: Instant,
    last_sample: Option<Instant>,
}

pub struct Worker {
    frames: Receiver<Sample>,
    recycled: SyncSender<Vec<u8>>,
}

pub fn channel() -> (Sampler, Worker) {
    // One RGB buffer travels from capture to OCR and back; a second one holds
    // the last recognized frame for saving. While the worker owns the
    // travelling buffer, capture skips sampling rather than queuing frames.
    let (send_frame, receive_frame) = sync_channel(1);
    let (return_buffer, reuse_buffer) = sync_channel(1);
    (
        Sampler {
            frames: send_frame,
            recycled: reuse_buffer,
            started: Instant::now(),
            last_sample: None,
        },
        Worker {
            frames: receive_frame,
            recycled: return_buffer,
        },
    )
}

impl Sampler {
    pub fn buffer(&self, now: Instant) -> Option<Vec<u8>> {
        if self
            .last_sample
            .is_some_and(|last| now.duration_since(last) < SAMPLE_INTERVAL)
        {
            return None;
        }
        self.recycled.try_recv().ok()
    }

    pub fn submit(&mut self, rgb: RgbImage, now: Instant) {
        let sample = Sample {
            rgb,
            timestamp: now.duration_since(self.started),
        };
        if self.frames.try_send(sample).is_ok() {
            self.last_sample = Some(now);
        }
    }
}

enum Status {
    Loading,
    Waiting,
    Reading(LiveReading),
    Published(PathBuf),
    Error(String),
}

impl Status {
    fn output_error(error: std::io::Error) -> Self {
        Self::Error(format!("OBS用ファイルを保存できません: {error}"))
    }

    fn message(&self, mode: Option<MatchMode>) -> String {
        let mode_label = match mode {
            Some(MatchMode::ThreePlayer) => "三麻",
            Some(MatchMode::FourPlayer) => "四麻",
            None => "未確定",
        };
        let detail: Cow<'_, str> = match self {
            Self::Loading => "認識用テンプレートを読み込んでいます。".into(),
            Self::Waiting => "認識用の映像を待っています。".into(),
            Self::Reading(reading) => match reading.rank {
                Some(rank) => {
                    let pending = if mode.is_some() {
                        "（確定した結果のみ保存します）"
                    } else {
                        "。対局種別を確定できないため、OBSの表示は維持します。"
                    };
                    format!(
                        "読み取り候補: {}{} {}/{}{}",
                        rank.tier, rank.stars, rank.points, rank.limit, pending
                    )
                    .into()
                }
                None if reading.is_result_screen => {
                    "段位・ポイントを確定できません。OBSの表示は維持します。".into()
                }
                None => "終局画面を待っています。".into(),
            },
            Self::Published(path) => {
                format!("OBS用ファイルに保存しました: {}", path.display()).into()
            }
            Self::Error(message) => message.as_str().into(),
        };
        format!("対局種別: {mode_label} — {detail}")
    }
}

struct Active {
    output: ObsOutput,
    status: Status,
}

pub struct Recognition {
    halt: Arc<AtomicBool>,
    active: Mutex<Active>,
    last_sample: Mutex<Option<RgbImage>>,
}

impl Recognition {
    pub fn start(
        worker: Worker,
        halt: Arc<AtomicBool>,
        templates: Result<PathBuf, String>,
        tesseract: OsString,
        output: ObsOutput,
    ) -> Arc<Self> {
        let recognition = Arc::new(Self {
            halt,
            active: Mutex::new(Active {
                output,
                status: Status::Loading,
            }),
            last_sample: Mutex::new(None),
        });
        let session = Arc::clone(&recognition);
        let spawn = thread::Builder::new()
            .name("live-recognition".into())
            .spawn(move || worker.run(&session, templates, tesseract));
        if let Err(error) = spawn {
            recognition.update_status(Status::Error(format!("認識を開始できません: {error}")));
        }
        recognition
    }

    fn active(&self) -> Result<MutexGuard<'_, Active>, String> {
        let active = self
            .active
            .lock()
            .map_err(|_| "認識の状態を取得できません。")?;
        if self.halt.load(Ordering::Acquire) {
            return Err(CAPTURE_CLOSED.into());
        }
        Ok(active)
    }

    pub fn stop(&self) -> Result<(), String> {
        // Synchronize with OBS publication, but never wait for OCR itself.
        let active = self.active.lock();
        self.halt.store(true, Ordering::Release);
        active
            .map(|_| ())
            .map_err(|_| "認識の状態を停止できません。".into())
    }

    pub fn status(&self) -> Result<String, String> {
        let active = self.active()?;
        Ok(active.status.message(active.output.active_mode()))
    }

    pub fn set_mode(&self, mode: Option<MatchMode>) -> Result<(), String> {
        let mut active = self.active()?;
        match active.output.set_mode(mode) {
            Ok(Some(path)) => active.status = Status::Published(path),
            Ok(None) => (),
            // The mode already changed; only its immediate publication failed.
            Err(error) => active.status = Status::output_error(error),
        }
        Ok(())
    }

    /// Saves the frame recognition last read, unscaled, as PNG.
    pub fn save_sample(&self, path: &Path) -> Result<(), String> {
        let sample = self
            .last_sample
            .lock()
            .map_err(|_| "キャプチャ画像を取得できません。")?
            .clone()
            .ok_or(
                "まだ認識に使った画像がありません。プレビューが表示されてから保存してください。",
            )?;
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent).map_err(|error| error.to_string())?;
        }
        sample
            .save_with_format(path, ImageFormat::Png)
            .map_err(|error| error.to_string())
    }

    /// Returns the previously kept frame's buffer for reuse.
    fn keep_sample(&self, sample: RgbImage) -> Vec<u8> {
        match self.last_sample.lock() {
            Ok(mut last) => last.replace(sample).map(RgbImage::into_raw),
            Err(_) => Some(sample.into_raw()),
        }
        .unwrap_or_default()
    }

    /// `None` when recognition already stopped; the caller writes directly.
    pub fn correct(&self, mode: MatchMode, text: &str) -> Option<std::io::Result<PathBuf>> {
        let mut active = self.active().ok()?;
        let written = active.output.correct(mode, text);
        if let Ok(path) = &written {
            active.status = Status::Published(path.clone());
        }
        Some(written)
    }

    fn update_status(&self, status: Status) -> bool {
        let Ok(mut active) = self.active() else {
            return false;
        };
        active.status = status;
        true
    }

    fn observe(
        &self,
        reading: majsoul_recognition::Result<LiveReading>,
        timestamp: Duration,
    ) -> bool {
        let Ok(mut active) = self.active() else {
            return false;
        };
        let publication = active
            .output
            .observe(reading.as_ref().ok().copied(), timestamp);
        active.status = match publication {
            Ok(Some(path)) => Status::Published(path),
            Ok(None) => match reading {
                Ok(reading)
                    if reading.is_result_screen
                        && matches!(active.status, Status::Published(_)) =>
                {
                    return true;
                }
                Ok(reading) => Status::Reading(reading),
                Err(error) => Status::Error(format!(
                    "読み取りエラー: {error}。Tesseractの設定を確認してください。"
                )),
            },
            Err(error) => Status::output_error(error),
        };
        true
    }
}

impl Worker {
    fn run(self, session: &Recognition, templates: Result<PathBuf, String>, tesseract: OsString) {
        if session.halt.load(Ordering::Acquire) {
            return;
        }
        let recognizer = match templates.and_then(|path| {
            Recognizer::load(&path, tesseract).map_err(|error| {
                format!(
                    "認識用テンプレートを読み込めません ({}): {error}",
                    path.display()
                )
            })
        }) {
            Ok(recognizer) => recognizer,
            Err(error) => {
                session.update_status(Status::Error(error));
                return;
            }
        };
        if !session.update_status(Status::Waiting) || self.recycled.try_send(Vec::new()).is_err() {
            return;
        }
        while let Ok(sample) = self.frames.recv() {
            if session.halt.load(Ordering::Acquire) {
                break;
            }
            let reading = recognizer.read_live(&sample.rgb);
            if !session.observe(reading, sample.timestamp)
                || self
                    .recycled
                    .try_send(session.keep_sample(sample.rgb))
                    .is_err()
            {
                break;
            }
        }
    }
}
