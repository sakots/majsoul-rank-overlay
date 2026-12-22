use std::{
    env,
    ffi::OsString,
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::Command,
};

const EXECUTABLE: &str = "tesseract.exe";
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

/// The path used when the setting is empty; a bare name lets the OS search `PATH` at launch.
pub fn default_path() -> OsString {
    if let Some(path) = env::var_os("TESSERACT_PATH").filter(|path| !path.is_empty()) {
        return path;
    }
    find("").map_or_else(|| "tesseract".into(), PathBuf::into_os_string)
}

/// Returns a usable `tesseract.exe`, installing it with WinGet when none is found.
pub fn resolve_or_install(configured: &str) -> Result<PathBuf, String> {
    let executable = match find(configured) {
        Some(executable) => executable,
        None => {
            install()?;
            find(configured).ok_or(
                "Tesseractの導入先を検出できませんでした。Tesseract 欄に tesseract.exe のフルパスを入力してください。",
            )?
        }
    };
    let output = Command::new(&executable)
        .arg("--list-langs")
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .map_err(|error| format!("Tesseractを起動できません: {error}"))?;
    let languages = String::from_utf8_lossy(&output.stdout);
    if !output.status.success() || !languages.lines().any(|line| line.trim() == "eng") {
        return Err(
            "Tesseractの英語データ（eng）を確認できません。導入時に英語データを追加してください。"
                .into(),
        );
    }
    Ok(executable)
}

fn install() -> Result<(), String> {
    let winget = env::var_os("LOCALAPPDATA")
        .map(|base| PathBuf::from(base).join(r"Microsoft\WindowsApps\winget.exe"))
        .filter(|path| path.is_file())
        .ok_or(
            "WinGetが見つかりません。App Installerを導入するか、Tesseractを手動で導入して Tesseract 欄にパスを入力してください。",
        )?;
    let status = Command::new(winget)
        .args([
            "install",
            "--id",
            "UB-Mannheim.TesseractOCR",
            "--exact",
            "--source",
            "winget",
            "--interactive",
        ])
        .status()
        .map_err(|error| format!("WinGetを起動できません: {error}"))?;
    if !status.success() {
        let code = status.code().unwrap_or_default() as u32;
        return Err(format!(
            "WinGetが正常に完了しませんでした（0x{code:08X}）。すでに導入済みの場合は Tesseract 欄にパスを入力してください。"
        ));
    }
    Ok(())
}

fn find(configured: &str) -> Option<PathBuf> {
    let configured = Path::new(configured);
    if configured.is_absolute() && configured.is_file() {
        return Some(configured.to_owned());
    }
    let installed = [
        ("ProgramFiles", "Tesseract-OCR"),
        ("ProgramFiles(x86)", "Tesseract-OCR"),
        ("LOCALAPPDATA", r"Programs\Tesseract-OCR"),
    ]
    .into_iter()
    .filter_map(|(variable, subdirectory)| {
        env::var_os(variable)
            .filter(|base| !base.is_empty())
            .map(|base| PathBuf::from(base).join(subdirectory))
    });
    let search = env::var_os("PATH")
        .map(|path| env::split_paths(&path).collect::<Vec<_>>())
        .unwrap_or_default();
    installed
        .chain(search)
        .filter(|directory| directory.is_absolute())
        .map(|directory| directory.join(EXECUTABLE))
        .find(|path| path.is_file())
}
