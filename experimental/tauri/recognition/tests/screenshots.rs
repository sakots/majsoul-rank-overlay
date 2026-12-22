use std::{
    env, fs,
    path::{Path, PathBuf},
    time::Duration,
};

use image::{Rgb, RgbImage, imageops};
use majsoul_recognition::{
    FrameReading,
    MatchMode::{FourPlayer, ThreePlayer},
    RankResult, Recognizer, Result,
    output::{Destinations, ObsOutput},
};

fn images() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../images")
}

fn recognizer() -> Result<Recognizer> {
    Recognizer::load(
        &images().join("templates"),
        env::var_os("TESSERACT_PATH").unwrap_or_else(|| "tesseract".into()),
    )
}

#[test]
fn existing_results() -> Result<()> {
    let recognizer = recognizer()?;
    let cases = [
        (
            "templates/result-screen.png",
            FourPlayer,
            "雀傑",
            1,
            732,
            1200,
        ),
        (
            "captures/3players/result/result-expert-2-238.png",
            ThreePlayer,
            "雀傑",
            2,
            238,
            1400,
        ),
        (
            "captures/3players/result/result-expert-2-286.png",
            ThreePlayer,
            "雀傑",
            2,
            286,
            1400,
        ),
        (
            "captures/3players/result/result-expert-2-310.png",
            ThreePlayer,
            "雀傑",
            2,
            310,
            1400,
        ),
        (
            "captures/3players/result/result-adept-2-327.png",
            ThreePlayer,
            "雀士",
            2,
            327,
            800,
        ),
        (
            "captures/3players/result/result-adept-3-500.png",
            ThreePlayer,
            "雀士",
            3,
            500,
            1000,
        ),
        (
            "captures/3players/result/result-saint-3-4500.png",
            ThreePlayer,
            "雀聖",
            3,
            4500,
            9000,
        ),
        (
            "captures/4players/result/result-expert-1-673.png",
            FourPlayer,
            "雀傑",
            1,
            673,
            1200,
        ),
        (
            "captures/4players/result/result-expert-1-503.png",
            FourPlayer,
            "雀傑",
            1,
            503,
            1200,
        ),
        (
            "captures/4players/result/result-novice-2-promotion.png",
            FourPlayer,
            "初心",
            2,
            0,
            80,
        ),
        (
            "captures/4players/result/result-adept-2-774.png",
            FourPlayer,
            "雀士",
            2,
            774,
            800,
        ),
        (
            "captures/4players/result/result-adept-3-500.png",
            FourPlayer,
            "雀士",
            3,
            500,
            1000,
        ),
        (
            "captures/4players/result/result-master-1-326.png",
            FourPlayer,
            "雀豪",
            1,
            326,
            2800,
        ),
        (
            "captures/3players/result/result-master-2-1600.png",
            ThreePlayer,
            "雀豪",
            2,
            1600,
            3200,
        ),
        // Short ultrawide frame: thin badge outlines need Lanczos3 upscaling.
        (
            "captures/4players/result/result-expert-3-1000.png",
            FourPlayer,
            "雀傑",
            3,
            1000,
            2000,
        ),
    ];
    let mut failures = Vec::new();
    for (file, mode, tier, stars, points, limit) in cases {
        let actual = recognizer.read_file(&images().join(file))?;
        let expected = FrameReading {
            is_result_screen: true,
            match_mode: Some(mode),
            rank: Some(RankResult {
                tier,
                stars,
                points,
                limit,
            }),
        };
        if actual != expected {
            failures.push(format!("{file}: expected {expected:?}, got {actual:?}"));
        }
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
    Ok(())
}

#[test]
fn real_frames_update_only_the_corresponding_obs_files() -> Result<()> {
    let recognizer = recognizer()?;
    let folder = tempfile::tempdir()?;
    let destinations = Destinations::new(
        folder.path().join("rank-3.txt"),
        folder.path().join("rank-4.txt"),
    )?;
    let mut output = ObsOutput::new(destinations, None);
    let read_live = |file: &str| -> Result<_> {
        let frame = image::open(images().join(file))?.into_rgb8();
        recognizer.read_live(&frame)
    };
    let mut seconds = 0;
    for (playing, result, mode, file, expected) in [
        (
            "captures/3players/in-play/east-1b.png",
            "captures/3players/result/result-expert-2-286.png",
            ThreePlayer,
            "rank-3.txt",
            "三麻 雀傑2 286/1400",
        ),
        (
            "captures/4players/in-play/east-1a-ok.png",
            "captures/4players/result/result-master-1-326.png",
            FourPlayer,
            "rank-4.txt",
            "四麻 雀豪1 326/2800",
        ),
    ] {
        let playing = read_live(playing)?;
        let result = read_live(result)?;
        assert_eq!(playing.label_mode, Some(mode));
        assert!(!playing.is_result_screen);
        assert_eq!(result.label_mode, None);
        let target = folder.path().join(file);
        for reading in [playing, playing, result] {
            assert_eq!(
                output.observe(Some(reading), Duration::from_secs(seconds))?,
                None
            );
            assert!(!target.exists());
            seconds += 1;
        }
        assert_eq!(
            output.observe(Some(result), Duration::from_secs(seconds))?,
            Some(target.clone())
        );
        assert_eq!(fs::read_to_string(&target)?, expected);
        if mode == ThreePlayer {
            assert!(!folder.path().join("rank-4.txt").exists());
        } else {
            assert_eq!(
                fs::read_to_string(folder.path().join("rank-3.txt"))?,
                "三麻 雀傑2 286/1400"
            );
        }
        seconds += 1;
    }
    Ok(())
}

#[test]
fn in_play_and_cropped_frames_do_not_invoke_ocr() -> Result<()> {
    let recognizer = Recognizer::load(&images().join("templates"), "missing-tesseract-executable")?;
    for file in [
        "captures/3players/in-play/east-1b.png",
        "captures/4players/in-play-friendly.png",
        "captures/4players/result/result-novice-1-cropped.png",
    ] {
        assert_eq!(
            recognizer.read_file(&images().join(file))?,
            FrameReading::default(),
            "{file}"
        );
    }
    Ok(())
}

#[test]
fn resized_and_padded_frames_keep_rank_and_points() -> Result<()> {
    let recognizer = recognizer()?;
    let frame = image::open(images().join("templates/result-screen.png"))?.into_rgb8();
    let expected = RankResult {
        tier: "雀傑",
        stars: 1,
        points: 732,
        limit: 1200,
    };
    let scaled = imageops::resize(&frame, 1282, 743, imageops::FilterType::Lanczos3);
    assert_eq!(recognizer.read(&scaled)?.rank, Some(expected));

    let viewport = imageops::crop_imm(&frame, 0, 45, 2563, 1439).to_image();
    let viewport = imageops::resize(&viewport, 1280, 719, imageops::FilterType::Lanczos3);
    let mut tall = RgbImage::from_pixel(1280, 1000, Rgb([0, 0, 0]));
    imageops::replace(&mut tall, &viewport, 0, 140);
    assert_eq!(recognizer.read(&tall)?.rank, Some(expected));
    Ok(())
}
