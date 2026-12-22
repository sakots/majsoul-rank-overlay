use std::{
    fs, io,
    path::{Path, PathBuf},
    sync::{Mutex, MutexGuard},
};

use majsoul_recognition::{
    MatchMode,
    output::{Destinations, write_if_changed},
};
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum MatchSelection {
    #[default]
    Auto,
    Three,
    Four,
}

impl MatchSelection {
    pub fn manual_mode(self) -> Option<MatchMode> {
        match self {
            Self::Auto => None,
            Self::Three => Some(MatchMode::ThreePlayer),
            Self::Four => Some(MatchMode::FourPlayer),
        }
    }
}

/// An empty Tesseract path means "search the standard install locations".
#[derive(Clone, Serialize)]
pub struct AppSettings {
    pub tesseract: String,
    pub mode: MatchSelection,
    pub three: PathBuf,
    pub four: PathBuf,
}

impl AppSettings {
    pub fn destinations(&self) -> Result<Destinations, String> {
        Destinations::new(self.three.clone(), self.four.clone())
    }
}

#[derive(Default, Deserialize)]
#[serde(default)]
struct Stored {
    tesseract: String,
    mode: MatchSelection,
    three: Option<PathBuf>,
    four: Option<PathBuf>,
}

pub struct SettingsStore {
    file: PathBuf,
    current: Mutex<AppSettings>,
    load_warning: Option<String>,
}

impl SettingsStore {
    /// A missing file means defaults; an unreadable one keeps the defaults
    /// without overwriting the file until the user saves.
    pub fn load(directory: &Path) -> Self {
        let file = directory.join("settings.json");
        let (stored, load_warning) = match fs::read(&file) {
            Ok(bytes) => match serde_json::from_slice::<Stored>(&bytes) {
                Ok(stored) => (stored, None),
                Err(error) => (
                    Stored::default(),
                    Some(format!(
                        "設定ファイルを読み込めないため既定値を使います ({}): {error}",
                        file.display()
                    )),
                ),
            },
            Err(error) if error.kind() == io::ErrorKind::NotFound => (Stored::default(), None),
            Err(error) => (
                Stored::default(),
                Some(format!(
                    "設定ファイルを読み込めないため既定値を使います ({}): {error}",
                    file.display()
                )),
            ),
        };
        let obs = directory.join("obs");
        let current = AppSettings {
            tesseract: stored.tesseract,
            mode: stored.mode,
            three: stored.three.unwrap_or_else(|| obs.join("rank-3.txt")),
            four: stored.four.unwrap_or_else(|| obs.join("rank-4.txt")),
        };
        Self {
            file,
            current: Mutex::new(current),
            load_warning,
        }
    }

    pub fn load_warning(&self) -> Option<&str> {
        self.load_warning.as_deref()
    }

    pub fn lock(&self) -> Result<MutexGuard<'_, AppSettings>, String> {
        self.current
            .lock()
            .map_err(|_| "設定を取得できません。".into())
    }

    /// Persists `next` and only then makes it current.
    pub fn replace(
        &self,
        current: &mut MutexGuard<'_, AppSettings>,
        next: AppSettings,
    ) -> Result<(), String> {
        let bytes = serde_json::to_vec_pretty(&next).map_err(|error| error.to_string())?;
        write_if_changed(&self.file, &bytes)
            .map_err(|error| format!("設定を保存できません ({}): {error}", self.file.display()))?;
        **current = next;
        Ok(())
    }
}
