mod live;
mod settings;
mod thumbnails;

use std::{
    env,
    ffi::OsString,
    path::PathBuf,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};

use image::{ExtendedColorType, RgbImage, codecs::jpeg::JpegEncoder};
use live::{CAPTURE_CLOSED, Recognition, Sampler};
use majsoul_recognition::output::{self, ObsOutput};
use serde::Serialize;
use settings::{AppSettings, MatchSelection, SettingsStore};
use tauri::{
    AppHandle, Manager, State, WebviewWindow, WindowEvent,
    ipc::Response,
    menu::{Menu, MenuItem, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
};
use thumbnails::{Slot, Thumbnails};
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
const NO_CAPTURE: &str = "キャプチャが停止しました。";

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct SettingsView {
    settings: AppSettings,
    detected_tesseract: String,
    warning: Option<String>,
}

fn default_tesseract() -> OsString {
    if let Some(path) = env::var_os("TESSERACT_PATH").filter(|path| !path.is_empty()) {
        return path;
    }
    for (variable, subdirectory) in [
        ("ProgramFiles", "Tesseract-OCR"),
        ("ProgramFiles(x86)", "Tesseract-OCR"),
        ("LOCALAPPDATA", "Programs/Tesseract-OCR"),
    ] {
        if let Some(base) = env::var_os(variable).filter(|base| !base.is_empty()) {
            let path = PathBuf::from(base).join(subdirectory).join("tesseract.exe");
            if path.is_file() {
                return path.into_os_string();
            }
        }
    }
    "tesseract".into()
}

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

/// False while the main window sits in the tray; no preview JPEG is made then.
#[derive(Clone)]
struct PreviewVisible(Arc<AtomicBool>);

struct CaptureFlags {
    latest: LatestFrame,
    sampler: Sampler,
    visible: PreviewVisible,
}

struct Preview {
    latest: LatestFrame,
    visible: PreviewVisible,
    sampler: Option<Sampler>,
    last_preview: Option<Instant>,
    preview_rgb: Vec<u8>,
}

fn copy_rgb(
    rgb: &mut Vec<u8>,
    rgba: &[u8],
    width: usize,
    height: usize,
    pitch: usize,
    step: usize,
) {
    rgb.clear();
    rgb.reserve_exact(width.div_ceil(step) * height.div_ceil(step) * 3);
    for row in rgba.chunks_exact(pitch).take(height).step_by(step) {
        for pixel in row[..width * 4].chunks_exact(4).step_by(step) {
            rgb.extend_from_slice(&pixel[..3]);
        }
    }
}

impl GraphicsCaptureApiHandler for Preview {
    type Flags = CaptureFlags;
    type Error = CaptureError;

    fn new(context: Context<Self::Flags>) -> Result<Self, Self::Error> {
        Ok(Self {
            latest: context.flags.latest,
            visible: context.flags.visible,
            sampler: Some(context.flags.sampler),
            last_preview: None,
            preview_rgb: Vec::new(),
        })
    }

    fn on_frame_arrived(
        &mut self,
        frame: &mut Frame,
        _: InternalCaptureControl,
    ) -> Result<(), Self::Error> {
        let (width, height) = (frame.width() as usize, frame.height() as usize);
        if width == 0 || height == 0 {
            return Ok(());
        }

        let now = Instant::now();
        let preview_due = self.visible.0.load(Ordering::Relaxed)
            && self
                .last_preview
                .is_none_or(|last| now.duration_since(last) >= Duration::from_millis(200));
        let sample_buffer = self
            .sampler
            .as_ref()
            .and_then(|sampler| sampler.buffer(now));
        if !preview_due && sample_buffer.is_none() {
            return Ok(());
        }

        let mut pixels = frame.buffer()?;
        let pitch = pixels.row_pitch() as usize;
        let rgba = pixels.as_raw_buffer();
        let sample = sample_buffer.map(|mut rgb| {
            copy_rgb(&mut rgb, rgba, width, height, pitch, 1);
            RgbImage::from_raw(width as u32, height as u32, rgb)
                .expect("RGB sample matches the captured frame dimensions")
        });

        if preview_due {
            let step = width.div_ceil(960).max(height.div_ceil(540));
            let rgb = if let Some(sample) = sample.as_ref().filter(|_| step == 1) {
                sample.as_raw()
            } else {
                copy_rgb(&mut self.preview_rgb, rgba, width, height, pitch, step);
                &self.preview_rgb
            };
            let mut jpeg = Vec::new();
            JpegEncoder::new_with_quality(&mut jpeg, 75).encode(
                rgb,
                width.div_ceil(step) as u32,
                height.div_ceil(step) as u32,
                ExtendedColorType::Rgb8,
            )?;
            *self
                .latest
                .lock()
                .map_err(|_| "プレビューを更新できません。")? = Some(jpeg);
            self.last_preview = Some(now);
        }

        if let (Some(sampler), Some(sample)) = (&mut self.sampler, sample) {
            sampler.submit(sample, now);
        }
        Ok(())
    }

    fn on_closed(&mut self) -> Result<(), Self::Error> {
        self.sampler = None;
        Ok(())
    }
}

struct Session {
    capture: CaptureControl<Preview, CaptureError>,
    latest: LatestFrame,
    recognition: Arc<Recognition>,
}

type CaptureState = Mutex<Option<Session>>;

fn running(current: &Option<Session>) -> Option<&Session> {
    current
        .as_ref()
        .filter(|session| !session.capture.is_finished())
}

fn stop(session: Option<Session>) -> Result<(), String> {
    let Some(session) = session else {
        return Ok(());
    };
    let recognition = session.recognition.stop();
    let capture = if session.capture.is_finished() {
        session.capture.wait()
    } else {
        session.capture.stop()
    };
    capture.map_err(|error| error.to_string()).and(recognition)
}

#[tauri::command]
async fn list_windows() -> Result<Vec<WindowEntry>, String> {
    Ok(windows()?.into_iter().map(|(entry, _)| entry).collect())
}

#[tauri::command]
async fn show_thumbnails(
    slots: Vec<Slot>,
    window: WebviewWindow,
    thumbnails: State<'_, Thumbnails>,
) -> Result<(), String> {
    let owner = window
        .hwnd()
        .map_err(|error| format!("サムネイルを表示できません: {error}"))?
        .0;
    thumbnails.show(owner, &slots, || {
        Ok(windows()?
            .into_iter()
            .map(|(entry, window)| (entry.id, window.as_raw_hwnd()))
            .collect())
    })
}

#[tauri::command]
async fn load_settings(store: State<'_, SettingsStore>) -> Result<SettingsView, String> {
    let settings = store.lock()?.clone();
    let warning = match settings
        .destinations()
        .and_then(|targets| create_outputs(&targets))
    {
        Ok(()) => store.load_warning().map(str::to_owned),
        Err(error) => Some(
            store
                .load_warning()
                .map_or(error.clone(), |warning| format!("{warning}\n{error}")),
        ),
    };
    Ok(SettingsView {
        settings,
        detected_tesseract: default_tesseract().to_string_lossy().into_owned(),
        warning,
    })
}

fn create_outputs(targets: &output::Destinations) -> Result<(), String> {
    targets
        .create_missing()
        .map_err(|error| format!("OBS用ファイルを作成できません: {error}"))
}

#[tauri::command]
async fn save_settings(
    tesseract: String,
    three: PathBuf,
    four: PathBuf,
    state: State<'_, CaptureState>,
    store: State<'_, SettingsStore>,
) -> Result<AppSettings, String> {
    let current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    if running(&current).is_some() {
        return Err("キャプチャを停止してから設定を保存してください。".into());
    }
    let mut settings = store.lock()?;
    let next = AppSettings {
        tesseract: tesseract.trim().to_owned(),
        mode: settings.mode,
        three,
        four,
    };
    let targets = next.destinations()?;
    store.replace(&mut settings, next.clone())?;
    create_outputs(&targets)?;
    Ok(next)
}

#[tauri::command]
async fn correct_output(
    mode: MatchSelection,
    text: String,
    state: State<'_, CaptureState>,
    store: State<'_, SettingsStore>,
) -> Result<String, String> {
    let mode = mode
        .manual_mode()
        .ok_or("修正する対局種別を選んでください。")?;
    let current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    let written =
        match running(&current).and_then(|session| session.recognition.correct(mode, &text)) {
            Some(written) => written,
            None => output::correct(&store.lock()?.destinations()?, mode, &text),
        };
    written
        .map(|path| path.to_string_lossy().into_owned())
        .map_err(|error| format!("手動修正を保存できません: {error}"))
}

#[tauri::command]
async fn start_capture(
    id: String,
    app: AppHandle,
    state: State<'_, CaptureState>,
    store: State<'_, SettingsStore>,
    visible: State<'_, PreviewVisible>,
) -> Result<(), String> {
    let mut current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    stop(current.take())?;
    let (_, window) = windows()?
        .into_iter()
        .find(|(entry, _)| entry.id == id)
        .ok_or("対象ウィンドウが見つかりません。一覧を更新してください。")?;
    let settings = store.lock()?.clone();
    let output = ObsOutput::new(settings.destinations()?, settings.mode.manual_mode());
    let templates = app
        .path()
        .resource_dir()
        .map(|dir| dir.join("templates"))
        .map_err(|error| format!("認識用テンプレートの場所を取得できません: {error}"));
    let tesseract = match settings.tesseract.as_str() {
        "" => default_tesseract(),
        path => path.into(),
    };
    let (sampler, worker) = live::channel();
    let latest = LatestFrame::default();
    let settings = Settings::new(
        window,
        CursorCaptureSettings::Default,
        DrawBorderSettings::Default,
        SecondaryWindowSettings::Default,
        MinimumUpdateIntervalSettings::Default,
        DirtyRegionSettings::Default,
        ColorFormat::Rgba8,
        CaptureFlags {
            latest: Arc::clone(&latest),
            sampler,
            visible: visible.inner().clone(),
        },
    );
    let capture = Preview::start_free_threaded(settings).map_err(|error| error.to_string())?;
    let recognition =
        Recognition::start(worker, capture.halt_handle(), templates, tesseract, output);
    *current = Some(Session {
        capture,
        latest,
        recognition,
    });
    Ok(())
}

#[tauri::command]
async fn save_capture(app: AppHandle, state: State<'_, CaptureState>) -> Result<String, String> {
    let directory = app
        .path()
        .app_local_data_dir()
        .map_err(|error| format!("保存先を取得できません: {error}"))?
        .join("captures");
    let now = unsafe { windows::Win32::System::SystemInformation::GetLocalTime() };
    let path = directory.join(format!(
        "majsoul-capture-{:04}{:02}{:02}-{:02}{:02}{:02}-{:03}.png",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, now.wMilliseconds
    ));
    // PNG encoding must not block preview polling, which shares the capture lock.
    let recognition = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?
        .as_ref()
        .map(|session| Arc::clone(&session.recognition))
        .ok_or(NO_CAPTURE)?;
    recognition
        .save_sample(&path)
        .map_err(|error| format!("キャプチャ画像を保存できません: {error}"))?;
    Ok(path.to_string_lossy().into_owned())
}

#[tauri::command]
async fn stop_capture(state: State<'_, CaptureState>) -> Result<(), String> {
    let mut current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    stop(current.take())
}

#[tauri::command]
async fn set_match_mode(
    mode: MatchSelection,
    state: State<'_, CaptureState>,
    store: State<'_, SettingsStore>,
) -> Result<(), String> {
    let current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    let mut settings = store.lock()?;
    let next = AppSettings {
        mode,
        ..settings.clone()
    };
    store.replace(&mut settings, next)?;
    match running(&current) {
        Some(session) => session.recognition.set_mode(mode.manual_mode()),
        None => Ok(()),
    }
}

#[tauri::command]
async fn recognition_status(state: State<'_, CaptureState>) -> Result<String, String> {
    let current = state
        .lock()
        .map_err(|_| "キャプチャの状態を取得できません。")?;
    let session = current.as_ref().ok_or(NO_CAPTURE)?;
    if session.capture.is_finished() {
        return Err(CAPTURE_CLOSED.into());
    }
    session.recognition.status()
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
        return Err(CAPTURE_CLOSED.into());
    }
    let session = current.as_ref().ok_or(NO_CAPTURE)?;
    let bytes = session
        .latest
        .lock()
        .map_err(|_| "プレビューを取得できません。")?
        .take()
        .unwrap_or_default();
    Ok(Response::new(bytes))
}

fn set_main_visible(app: &AppHandle, visible: bool) {
    app.state::<PreviewVisible>()
        .0
        .store(visible, Ordering::Relaxed);
    if let Some(window) = app.get_webview_window("main") {
        let _ = if visible {
            window
                .show()
                .and_then(|()| window.unminimize())
                .and_then(|()| window.set_focus())
        } else {
            window.hide()
        };
    }
}

fn quit(app: &AppHandle) {
    if let Ok(mut current) = app.state::<CaptureState>().lock() {
        let _ = stop(current.take());
    }
    app.exit(0);
}

fn main() {
    tauri::Builder::default()
        .manage(CaptureState::default())
        .manage(Thumbnails::default())
        .manage(PreviewVisible(Arc::new(AtomicBool::new(true))))
        .setup(|app| {
            let directory = app.path().app_local_data_dir()?;
            app.manage(SettingsStore::load(&directory));
            let show = MenuItem::with_id(app, "show", "メイン画面", true, None::<&str>)?;
            let exit = MenuItem::with_id(app, "quit", "終了", true, None::<&str>)?;
            let menu =
                Menu::with_items(app, &[&show, &PredefinedMenuItem::separator(app)?, &exit])?;
            TrayIconBuilder::with_id("main")
                .icon(
                    app.default_window_icon()
                        .cloned()
                        .ok_or("アプリアイコンがありません。")?,
                )
                .tooltip("雀魂段位メーター（Tauri開発版）")
                .menu(&menu)
                .show_menu_on_left_click(false)
                .on_menu_event(|app, event| match event.id().as_ref() {
                    "show" => set_main_visible(app, true),
                    "quit" => quit(app),
                    _ => {}
                })
                .on_tray_icon_event(|tray, event| {
                    if let TrayIconEvent::Click {
                        button: MouseButton::Left,
                        button_state: MouseButtonState::Up,
                        ..
                    } = event
                    {
                        set_main_visible(tray.app_handle(), true);
                    }
                })
                .build(app)?;
            Ok(())
        })
        .on_window_event(|window, event| {
            // Closing keeps capture and OBS output running from the tray.
            if let WindowEvent::CloseRequested { api, .. } = event {
                api.prevent_close();
                set_main_visible(window.app_handle(), false);
            }
        })
        .invoke_handler(tauri::generate_handler![
            list_windows,
            show_thumbnails,
            load_settings,
            save_settings,
            correct_output,
            start_capture,
            stop_capture,
            save_capture,
            set_match_mode,
            recognition_status,
            preview_frame
        ])
        .run(tauri::generate_context!())
        .expect("Tauri development preview failed");
}
