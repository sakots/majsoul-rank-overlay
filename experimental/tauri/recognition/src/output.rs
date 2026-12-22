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

pub struct ObsOutput {
    directory: PathBuf,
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
    pub fn new(directory: PathBuf, manual_mode: Option<MatchMode>) -> Self {
        Self {
            directory,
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
                return publish_ready(&self.directory, result, mode);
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
        publish_ready(&self.directory, result, destination)
    }
}

fn publish_ready(
    directory: &Path,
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
    let (filename, label) = match mode {
        MatchMode::ThreePlayer => ("rank-3.txt", "三麻"),
        MatchMode::FourPlayer => ("rank-4.txt", "四麻"),
    };
    let destination = directory.join(filename);
    let RankResult {
        tier,
        stars,
        points,
        limit,
    } = candidate.rank;
    let text = format!("{label} {tier}{stars} {points}/{limit}");
    match fs::read(&destination) {
        Ok(existing) if existing == text.as_bytes() => {}
        Ok(_) => replace(directory, &destination, text.as_bytes())?,
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            replace(directory, &destination, text.as_bytes())?;
        }
        Err(error) => return Err(error),
    }
    result.state = ResultState::Saved(mode);
    Ok(Some(destination))
}

fn replace(directory: &Path, destination: &Path, bytes: &[u8]) -> io::Result<()> {
    fs::create_dir_all(directory)?;
    let mut temporary = NamedTempFile::new_in(directory)?;
    temporary.write_all(bytes)?;
    temporary
        .persist(destination)
        .map_err(|error| error.error)?;
    Ok(())
}
