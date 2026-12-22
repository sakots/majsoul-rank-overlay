use std::{
    fs,
    io::{self, Write},
    path::{Path, PathBuf},
    time::Duration,
};

use tempfile::NamedTempFile;

use crate::{LiveReading, MatchMode, RankResult};

const MODE_RETENTION: Duration = Duration::from_secs(60);
const RANK_CONFIRMATION: Duration = Duration::from_secs(1);

/// Validated OBS text files for each match mode.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Destinations {
    three: PathBuf,
    four: PathBuf,
}

impl Destinations {
    pub fn new(three: PathBuf, four: PathBuf) -> Result<Self, String> {
        for (label, path) in [("三麻", &three), ("四麻", &four)] {
            if !path.is_absolute() || path.file_name().is_none() {
                return Err(format!(
                    "{label}の出力先はファイルのフルパスで指定してください。"
                ));
            }
            if path.is_dir() {
                return Err(format!("{label}の出力先にフォルダーは指定できません。"));
            }
        }
        // Windows paths are case-insensitive.
        if three.to_string_lossy().to_lowercase() == four.to_string_lossy().to_lowercase() {
            return Err("三麻と四麻の出力先は別のファイルにしてください。".into());
        }
        Ok(Self { three, four })
    }

    /// Creates absent files empty so OBS can select them before the first result.
    pub fn create_missing(&self) -> io::Result<()> {
        for path in [&self.three, &self.four] {
            if let Some(parent) = path.parent() {
                fs::create_dir_all(parent)?;
            }
            match fs::File::create_new(path) {
                Ok(_) => {}
                Err(error) if error.kind() == io::ErrorKind::AlreadyExists => {}
                Err(error) => return Err(error),
            }
        }
        Ok(())
    }

    pub fn path(&self, mode: MatchMode) -> &Path {
        match mode {
            MatchMode::ThreePlayer => &self.three,
            MatchMode::FourPlayer => &self.four,
        }
    }
}

/// Writes a manual correction such as `雀傑1 673/1200` to the chosen mode only.
pub fn correct(destinations: &Destinations, mode: MatchMode, text: &str) -> io::Result<PathBuf> {
    if text.contains(['\r', '\n']) {
        return Err(invalid_correction());
    }
    let text = text.trim();
    let text = text
        .strip_prefix("三麻")
        .or_else(|| text.strip_prefix("四麻"))
        .unwrap_or(text)
        .trim_start();
    if text.is_empty() {
        return Err(invalid_correction());
    }
    let destination = destinations.path(mode);
    write_if_changed(destination, format!("{} {text}", label(mode)).as_bytes())?;
    Ok(destination.to_path_buf())
}

fn invalid_correction() -> io::Error {
    io::Error::new(
        io::ErrorKind::InvalidInput,
        "段位とポイントを1行で入力してください。",
    )
}

fn label(mode: MatchMode) -> &'static str {
    match mode {
        MatchMode::ThreePlayer => "三麻",
        MatchMode::FourPlayer => "四麻",
    }
}

/// Atomically replaces `destination` unless it already holds `bytes`.
pub fn write_if_changed(destination: &Path, bytes: &[u8]) -> io::Result<()> {
    match fs::read(destination) {
        Ok(existing) if existing == bytes => return Ok(()),
        Ok(_) => {}
        Err(error) if error.kind() == io::ErrorKind::NotFound => {}
        Err(error) => return Err(error),
    }
    let directory = destination
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or(Path::new("."));
    fs::create_dir_all(directory)?;
    let mut temporary = NamedTempFile::new_in(directory)?;
    temporary.write_all(bytes)?;
    temporary
        .persist(destination)
        .map_err(|error| error.error)?;
    Ok(())
}

pub struct ObsOutput {
    destinations: Destinations,
    manual_mode: Option<MatchMode>,
    play_mode: Option<(MatchMode, Duration)>,
    result: Option<OpenResult>,
}

struct OpenResult {
    state: ResultState,
    missed_frame: bool,
}

enum ResultState {
    Pending {
        mode: Option<MatchMode>,
        candidate: Option<Candidate>,
    },
    Saved(MatchMode),
    Blocked,
}

struct Candidate {
    rank: RankResult,
    since: Duration,
    last_badge: Option<MatchMode>,
    stable: bool,
}

impl ObsOutput {
    pub fn new(destinations: Destinations, manual_mode: Option<MatchMode>) -> Self {
        Self {
            destinations,
            manual_mode,
            play_mode: None,
            result: None,
        }
    }

    pub fn active_mode(&self) -> Option<MatchMode> {
        self.manual_mode.or(match &self.result {
            Some(result) => match result.state {
                ResultState::Pending { mode, .. } => mode,
                ResultState::Saved(mode) => Some(mode),
                ResultState::Blocked => None,
            },
            None => self.play_mode.map(|(mode, _)| mode),
        })
    }

    /// The result still on screen must not overwrite a manual correction.
    pub fn correct(&mut self, mode: MatchMode, text: &str) -> io::Result<PathBuf> {
        let destination = correct(&self.destinations, mode, text)?;
        if let Some(result) = &mut self.result
            && matches!(result.state, ResultState::Pending { .. })
        {
            result.state = ResultState::Blocked;
        }
        Ok(destination)
    }

    /// An open, unsaved Auto result may use a manual choice immediately. Other
    /// changes apply to the next result, not the one still on screen.
    pub fn set_mode(&mut self, mode: Option<MatchMode>) -> io::Result<Option<PathBuf>> {
        if mode == self.manual_mode {
            return Ok(None);
        }
        let was_auto = self.manual_mode.is_none();
        self.manual_mode = mode;
        self.play_mode = None;
        if let Some(result) = &mut self.result {
            if let (true, Some(mode), ResultState::Pending { mode: detected, .. }) =
                (was_auto, mode, &mut result.state)
            {
                *detected = None;
                return publish_ready(&self.destinations, result, mode);
            }
            result.state = ResultState::Blocked;
        }
        Ok(None)
    }

    /// A missing capture or recognition failure is `None`, not a non-result frame.
    /// Returns the destination once a result settles, even if its bytes are unchanged.
    pub fn observe(
        &mut self,
        reading: Option<LiveReading>,
        timestamp: Duration,
    ) -> io::Result<Option<PathBuf>> {
        if self
            .play_mode
            .is_some_and(|(_, seen)| timestamp.saturating_sub(seen) >= MODE_RETENTION)
        {
            self.play_mode = None;
        }

        let Some(frame) = reading.filter(|frame| frame.is_result_screen) else {
            if let Some(result) = &mut self.result {
                let is_playing = reading.is_some();
                // One non-result frame during animation does not close the result.
                if !is_playing || !result.missed_frame {
                    result.missed_frame = is_playing;
                    if let ResultState::Pending { candidate, .. } = &mut result.state {
                        *candidate = None;
                    }
                    return Ok(None);
                }
                self.result = None;
            }
            if self.manual_mode.is_none()
                && let Some(mode) = reading.and_then(|frame| frame.label_mode)
            {
                self.play_mode = Some((mode, timestamp));
            }
            return Ok(None);
        };

        let result = self.result.get_or_insert_with(|| OpenResult {
            state: ResultState::Pending {
                mode: frame
                    .label_mode
                    .or(self.play_mode.take().map(|(mode, _)| mode)),
                candidate: None,
            },
            missed_frame: false,
        });
        result.missed_frame = false;
        let ResultState::Pending { mode, candidate } = &mut result.state else {
            return Ok(None);
        };
        if self.manual_mode.is_none() && mode.is_none() {
            *mode = frame.label_mode;
        }

        let Some(rank) = frame.rank else {
            *candidate = None;
            return Ok(None);
        };
        let badge = match candidate {
            Some(previous) if previous.rank == rank => {
                previous.stable |= timestamp.saturating_sub(previous.since) >= RANK_CONFIRMATION;
                let confirmed = frame
                    .badge_mode
                    .filter(|_| frame.badge_mode == previous.last_badge);
                previous.last_badge = frame.badge_mode;
                confirmed
            }
            _ => {
                *candidate = Some(Candidate {
                    rank,
                    since: timestamp,
                    last_badge: frame.badge_mode,
                    stable: false,
                });
                None
            }
        };
        let Some(destination) = self.manual_mode.or(*mode).or(badge) else {
            return Ok(None);
        };
        publish_ready(&self.destinations, result, destination)
    }
}

fn publish_ready(
    destinations: &Destinations,
    result: &mut OpenResult,
    mode: MatchMode,
) -> io::Result<Option<PathBuf>> {
    let ResultState::Pending {
        candidate: Some(candidate),
        ..
    } = &result.state
    else {
        return Ok(None);
    };
    if !candidate.stable {
        return Ok(None);
    }
    let destination = destinations.path(mode);
    let RankResult {
        tier,
        stars,
        points,
        limit,
    } = candidate.rank;
    let text = format!("{} {tier}{stars} {points}/{limit}", label(mode));
    write_if_changed(destination, text.as_bytes())?;
    result.state = ResultState::Saved(mode);
    Ok(Some(destination.to_path_buf()))
}
