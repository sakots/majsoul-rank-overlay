use std::{
    fs, io,
    path::{Path, PathBuf},
    time::{Duration, UNIX_EPOCH},
};

use majsoul_recognition::{
    LiveReading, MatchMode,
    MatchMode::{FourPlayer, ThreePlayer},
    RankResult,
    output::{self, Destinations, ObsOutput},
};

const ORIGINAL: RankResult = RankResult {
    tier: "雀傑",
    stars: 1,
    points: 673,
    limit: 1200,
};
const UPDATED: RankResult = RankResult {
    points: 503,
    ..ORIGINAL
};

fn result(rank: RankResult, label: Option<MatchMode>, badge: Option<MatchMode>) -> LiveReading {
    LiveReading {
        is_result_screen: true,
        rank: Some(rank),
        label_mode: label,
        badge_mode: badge,
    }
}

fn playing(label: Option<MatchMode>) -> LiveReading {
    LiveReading {
        is_result_screen: false,
        rank: None,
        label_mode: label,
        badge_mode: None,
    }
}

fn observe(output: &mut ObsOutput, at: u64, frame: LiveReading) -> io::Result<Option<PathBuf>> {
    output.observe(Some(frame), Duration::from_secs(at))
}

fn destinations(directory: &Path) -> Destinations {
    Destinations::new(directory.join("rank-3.txt"), directory.join("rank-4.txt"))
        .expect("test destinations are valid")
}

#[test]
fn destinations_must_be_two_distinct_absolute_files() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("rank-3.txt");
    assert!(Destinations::new("rank-3.txt".into(), folder.path().join("rank-4.txt")).is_err());
    assert!(Destinations::new(three.clone(), three.clone()).is_err());
    assert!(Destinations::new(three.clone(), folder.path().into()).is_err());
    let valid = Destinations::new(three.clone(), folder.path().join("obs/rank-4.txt"))
        .map_err(io::Error::other)?;
    assert_eq!(valid.path(ThreePlayer), three);
    assert_eq!(valid.path(FourPlayer), folder.path().join("obs/rank-4.txt"));
    Ok(())
}

#[test]
fn missing_destinations_are_created_empty_and_existing_ones_kept() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("obs/rank-3.txt");
    let four = folder.path().join("rank-4.txt");
    fs::write(&four, "四麻 雀傑1 673/1200")?;
    let targets = Destinations::new(three.clone(), four.clone()).map_err(io::Error::other)?;
    targets.create_missing()?;
    targets.create_missing()?;
    assert_eq!(fs::read(&three)?, b"");
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 673/1200".as_bytes());
    Ok(())
}

#[test]
fn correction_rewrites_only_the_chosen_destination() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("three/obs.txt");
    let four = folder.path().join("four/obs.txt");
    let targets = Destinations::new(three.clone(), four.clone()).map_err(io::Error::other)?;
    assert_eq!(
        output::correct(&targets, ThreePlayer, " 三麻 雀傑2 238/1400 ")?,
        three
    );
    assert_eq!(fs::read(&three)?, "三麻 雀傑2 238/1400".as_bytes());
    assert!(!four.exists());
    assert_eq!(fs::read_dir(three.parent().unwrap())?.count(), 1);

    for invalid in ["雀傑2\n238/1400", " 三麻 ", ""] {
        let error = output::correct(&targets, ThreePlayer, invalid).unwrap_err();
        assert_eq!(error.kind(), io::ErrorKind::InvalidInput);
    }
    assert_eq!(fs::read(&three)?, "三麻 雀傑2 238/1400".as_bytes());
    Ok(())
}

#[test]
fn open_result_does_not_overwrite_a_correction() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let four = folder.path().join("rank-4.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), None);
    let frame = result(ORIGINAL, Some(FourPlayer), Some(FourPlayer));
    observe(&mut output, 0, frame)?;
    assert_eq!(output.correct(FourPlayer, "雀傑1 700/1200")?, four);
    assert_eq!(observe(&mut output, 1, frame)?, None);
    assert_eq!(observe(&mut output, 2, frame)?, None);
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 700/1200".as_bytes());

    // The next result is recognized normally.
    observe(&mut output, 3, playing(None))?;
    observe(&mut output, 4, playing(None))?;
    observe(&mut output, 5, frame)?;
    assert_eq!(observe(&mut output, 6, frame)?, Some(four.clone()));
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 673/1200".as_bytes());
    Ok(())
}

#[test]
fn entry_label_overrides_play_label_and_repeated_badge() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("rank-3.txt");
    let four = folder.path().join("rank-4.txt");
    fs::write(&three, "三麻 前回の結果")?;
    let mut output = ObsOutput::new(destinations(folder.path()), None);
    observe(&mut output, 0, playing(Some(ThreePlayer)))?;
    let frame = result(ORIGINAL, Some(FourPlayer), Some(ThreePlayer));
    assert_eq!(observe(&mut output, 2, frame)?, None);
    assert_eq!(output.active_mode(), Some(FourPlayer));
    assert_eq!(observe(&mut output, 3, frame)?, Some(four.clone()));
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 673/1200".as_bytes());
    assert_eq!(fs::read(&three)?, "三麻 前回の結果".as_bytes());
    Ok(())
}

#[test]
fn play_label_expires_at_sixty_seconds_but_survives_an_open_result() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("rank-3.txt");
    let four = folder.path().join("rank-4.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), None);
    let no_label = result(ORIGINAL, None, None);
    observe(&mut output, 0, playing(Some(ThreePlayer)))?;
    observe(&mut output, 60, no_label)?;
    assert_eq!(observe(&mut output, 61, no_label)?, None);
    assert_eq!(output.active_mode(), None);
    assert!(!three.exists() && !four.exists());

    // Only the second non-result is a confirmed return to the game.
    observe(&mut output, 62, playing(Some(FourPlayer)))?;
    observe(&mut output, 63, playing(Some(ThreePlayer)))?;
    observe(&mut output, 122, no_label)?;
    assert_eq!(
        observe(
            &mut output,
            123,
            result(ORIGINAL, Some(FourPlayer), Some(FourPlayer))
        )?,
        Some(three.clone())
    );
    assert_eq!(fs::read(&three)?, "三麻 雀傑1 673/1200".as_bytes());
    assert!(!four.exists());
    Ok(())
}

#[test]
fn badge_fallback_needs_matching_consecutive_badges_and_a_stable_rank() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("rank-3.txt");
    let four = folder.path().join("rank-4.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), None);
    let initial = result(ORIGINAL, None, Some(ThreePlayer));
    let updated = result(UPDATED, None, Some(ThreePlayer));
    let conflicting = result(UPDATED, None, Some(FourPlayer));
    let unknown = result(UPDATED, None, None);
    observe(&mut output, 0, initial)?;
    observe(&mut output, 1, conflicting)?;
    output.observe(Some(conflicting), Duration::from_millis(1999))?;
    observe(&mut output, 2, updated)?;
    observe(&mut output, 3, unknown)?;
    assert_eq!(observe(&mut output, 4, updated)?, None);
    assert!(!three.exists() && !four.exists());
    assert_eq!(observe(&mut output, 5, updated)?, Some(three.clone()));
    assert_eq!(output.active_mode(), Some(ThreePlayer));
    assert_eq!(fs::read(&three)?, "三麻 雀傑1 503/1200".as_bytes());
    assert!(!four.exists());
    Ok(())
}

#[test]
fn manual_pick_recovers_an_open_auto_result_but_later_switches_wait() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let directory = folder.path().join("obs");
    let three = directory.join("rank-3.txt");
    let four = directory.join("rank-4.txt");
    let isolated = folder.path().join("rank-3.txt");
    fs::write(&isolated, "本番の結果")?;
    let mut output = ObsOutput::new(destinations(&directory), None);
    let no_label = result(ORIGINAL, None, None);
    observe(&mut output, 0, no_label)?;
    assert_eq!(observe(&mut output, 1, no_label)?, None);
    assert!(!directory.exists());
    assert_eq!(output.set_mode(Some(ThreePlayer))?, Some(three.clone()));
    assert_eq!(fs::read(&three)?, "三麻 雀傑1 673/1200".as_bytes());
    assert_eq!(fs::read(&isolated)?, "本番の結果".as_bytes());

    assert_eq!(output.set_mode(Some(FourPlayer))?, None);
    observe(&mut output, 2, playing(Some(FourPlayer)))?;
    output.observe(None, Duration::from_secs(3))?;
    observe(&mut output, 4, playing(Some(FourPlayer)))?;
    let changed = result(UPDATED, None, None);
    observe(&mut output, 5, changed)?;
    assert_eq!(observe(&mut output, 6, changed)?, None);
    assert!(!four.exists());
    observe(&mut output, 7, playing(None))?;
    observe(&mut output, 8, playing(None))?;
    observe(&mut output, 9, changed)?;
    assert_eq!(observe(&mut output, 10, changed)?, Some(four.clone()));
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 503/1200".as_bytes());
    assert_eq!(fs::read(&three)?, "三麻 雀傑1 673/1200".as_bytes());
    Ok(())
}

#[test]
fn a_result_opened_in_manual_mode_cannot_be_reassigned_before_close() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let three = folder.path().join("rank-3.txt");
    let four = folder.path().join("rank-4.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), Some(FourPlayer));
    let frame = result(ORIGINAL, Some(ThreePlayer), Some(ThreePlayer));
    observe(&mut output, 0, frame)?;

    // Auto must not adopt the old result, even though it has a clear mode label.
    assert_eq!(output.set_mode(None)?, None);
    observe(&mut output, 1, frame)?;
    assert_eq!(observe(&mut output, 2, frame)?, None);
    assert_eq!(output.set_mode(Some(ThreePlayer))?, None);
    assert_eq!(observe(&mut output, 3, frame)?, None);
    assert!(!three.exists() && !four.exists());

    observe(&mut output, 4, playing(None))?;
    observe(&mut output, 5, playing(None))?;
    observe(&mut output, 6, frame)?;
    assert_eq!(observe(&mut output, 7, frame)?, Some(three.clone()));
    assert_eq!(fs::read(&three)?, "三麻 雀傑1 673/1200".as_bytes());
    assert!(!four.exists());
    Ok(())
}

#[test]
fn missing_or_unrecognized_frames_clear_the_pending_rank() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let path = folder.path().join("rank-3.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), None);
    let original = result(ORIGINAL, None, None);
    observe(&mut output, 0, original)?;
    observe(&mut output, 1, original)?;
    output.observe(None, Duration::from_secs(2))?;
    assert_eq!(output.set_mode(Some(ThreePlayer))?, None);
    observe(&mut output, 3, original)?;
    observe(
        &mut output,
        4,
        LiveReading {
            rank: None,
            ..original
        },
    )?;
    assert_eq!(observe(&mut output, 5, original)?, None);
    assert!(!path.exists());
    assert_eq!(observe(&mut output, 6, original)?, Some(path.clone()));
    assert_eq!(fs::read(&path)?, "三麻 雀傑1 673/1200".as_bytes());
    Ok(())
}

#[test]
fn unchanged_bytes_are_not_replaced_even_when_a_later_match_settles() -> io::Result<()> {
    let folder = tempfile::tempdir()?;
    let four = folder.path().join("rank-4.txt");
    let mut output = ObsOutput::new(destinations(folder.path()), Some(FourPlayer));
    let frame = result(ORIGINAL, Some(ThreePlayer), Some(ThreePlayer));
    observe(&mut output, 0, frame)?;
    assert_eq!(observe(&mut output, 1, frame)?, Some(four.clone()));
    let timestamp = UNIX_EPOCH + Duration::from_secs(1_600_000_000);
    fs::File::options()
        .write(true)
        .open(&four)?
        .set_modified(timestamp)?;
    let changed = result(UPDATED, None, None);
    observe(&mut output, 2, playing(None))?;
    observe(&mut output, 3, changed)?;
    assert_eq!(observe(&mut output, 4, changed)?, None);
    assert_eq!(fs::read(&four)?, "四麻 雀傑1 673/1200".as_bytes());
    observe(&mut output, 5, playing(None))?;
    observe(&mut output, 6, playing(None))?;
    observe(&mut output, 7, frame)?;
    assert_eq!(observe(&mut output, 8, frame)?, Some(four.clone()));
    assert_eq!(fs::metadata(&four)?.modified()?, timestamp);
    assert!(!folder.path().join("rank-3.txt").exists());
    assert_eq!(fs::read_dir(folder.path())?.count(), 1);
    Ok(())
}
