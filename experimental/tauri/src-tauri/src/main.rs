use std::{
    sync::{Arc, Mutex},
    time::{Duration, Instant},
};

use image::{ExtendedColorType, codecs::jpeg::JpegEncoder};
use serde::Serialize;
use tauri::{State, ipc::Response};
use windows_capture::{
    capture::{CaptureControl, Context, GraphicsCaptureApiHandler},
    frame::Frame,
    graphics_capture_api::InternalCaptureControl,
    settings::{
        ColorFormat, CursorCaptureSettings, DirtyRegionSettings, DrawBorderSettings,
        MinimumUpdateIntervalSettings, SecondaryWindowSettings, Settings,
    },
    window::Window,
};

type CaptureError = Box<dyn std::error::Error + Send + Sync>;
type LatestFrame = Arc<Mutex<Option<Vec<u8>>>>;

#[derive(Serialize)]
struct WindowEntry {
    id: String,
    title: String,
}

fn windows() -> Result<Vec<(WindowEntry, Window)>, String> {
    let mut entries = Vec::new();
    for window in Window::enumerate().map_err(|e| e.to_string())? {
        let (Ok(pid), Ok(title)) = (window.process_id(), window.title()) else {
            continue;
        };
        if pid == std::process::id() || title.trim().is_empty() {
            continue;
        }
        let id = format!("{:p}:{pid}", window.as_raw_hwnd());
        entries.push((WindowEntry { id, title }, window));
    }
    entries.sort_by(|a, b| a.0.title.cmp(&b.0.title));
    Ok(entries)
}

struct Preview {
    latest: LatestFrame,
    last_frame: Option<Instant>,
    unpadded: Vec<u8>,
    rgb: Vec<u8>,
}

impl GraphicsCaptureApiHandler for Preview {
    type Flags = LatestFrame;
    type Error = CaptureError;

    fn new(context: Context<Self::Flags>) -> Result<Self, Self::Error> {
        Ok(Self {
            latest: context.flags,
            last_frame: None,
            unpadded: Vec::new(),
            rgb: Vec::new(),
        })
    }

    fn on_frame_arrived(
        &mut self,
        frame: &mut Frame,
        _: InternalCaptureControl,
    ) -> Result<(), Self::Error> {
        let now = Instant::now();
        if self
            .last_frame
            .is_some_and(|last| now.duration_since(last) < Duration::from_millis(200))
        {
            return Ok(());
        }
        let (width, height) = (frame.width() as usize, frame.height() as usize);
        if width == 0 || height == 0 {
            return Ok(());
        }
        self.last_frame = Some(now);

        let step = width.div_ceil(960).max(height.div_ceil(540));
        let pixels = frame.buffer()?;
        let rgba = pixels.as_nopadding_buffer(&mut self.unpadded);
        self.rgb.clear();
        for y in (0..height).step_by(step) {
            for x in (0..width).step_by(step) {
                let offset = (y * width + x) * 4;
                self.rgb.extend_from_slice(&rgba[offset..offset + 3]);
            }
        }
        let mut jpeg = Vec::new();
        JpegEncoder::new_with_quality(&mut jpeg, 75).encode(
            &self.rgb,
            width.div_ceil(step) as u32,
            height.div_ceil(step) as u32,
            ExtendedColorType::Rgb8,
        )?;
        *self
            .latest
            .lock()
            .map_err(|_| "プレビューを更新できません。")? = Some(jpeg);
        Ok(())
    }
}

struct Session {
    capture: CaptureControl<Preview, CaptureError>,
    latest: LatestFrame,
}

type CaptureState = Mutex<Option<Session>>;

fn stop(session: Option<Session>) -> Result<(), String> {
    if let Some(session) = session {
        if session.capture.is_finished() {
            session.capture.wait().map_err(|e| e.to_string())?;
        } else {
            session.capture.stop().map_err(|e| e.to_string())?;
        }
    }
    Ok(())
}

#[tauri::command]
async fn list_windows() -> Result<Vec<WindowEntry>, String> {
    Ok(windows()?.into_iter().map(|(entry, _)| entry).collect())
}

#[tauri::command]
async fn start_capture(id: String, state: State<'_, CaptureState>) -> Result<(), String> {
    let mut current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    stop(current.take())?;
    let (_, window) = windows()?
        .into_iter()
        .find(|(entry, _)| entry.id == id)
        .ok_or("対象ウィンドウが見つかりません。一覧を更新してください。")?;
    let latest = LatestFrame::default();
    let settings = Settings::new(
        window,
        CursorCaptureSettings::Default,
        DrawBorderSettings::Default,
        SecondaryWindowSettings::Default,
        MinimumUpdateIntervalSettings::Default,
        DirtyRegionSettings::Default,
        ColorFormat::Rgba8,
        Arc::clone(&latest),
    );
    let capture = Preview::start_free_threaded(settings).map_err(|e| e.to_string())?;
    *current = Some(Session { capture, latest });
    Ok(())
}

#[tauri::command]
async fn stop_capture(state: State<'_, CaptureState>) -> Result<(), String> {
    let mut current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    stop(current.take())
}

#[tauri::command]
async fn preview_frame(state: State<'_, CaptureState>) -> Result<Response, String> {
    let mut current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    if current
        .as_ref()
        .is_some_and(|session| session.capture.is_finished())
    {
        stop(current.take())?;
        return Err("キャプチャ対象が閉じました。".into());
    }
    let Some(session) = current.as_ref() else {
        return Err("キャプチャが停止しました。".into());
    };
    let bytes = session
        .latest
        .lock()
        .map_err(|_| "プレビューを取得できません。")?
        .take()
        .unwrap_or_default();
    Ok(Response::new(bytes))
}

fn main() {
    tauri::Builder::default()
        .manage(CaptureState::default())
        .invoke_handler(tauri::generate_handler![
            list_windows,
            start_capture,
            stop_capture,
            preview_frame
        ])
        .run(tauri::generate_context!())
        .expect("Tauri development preview failed");
}
