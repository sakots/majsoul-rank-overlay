use std::{env, path::Path};

use majsoul_recognition::{MatchMode, Recognizer, Result};

fn main() -> Result<()> {
    let usage =
        "usage: majsoul-recognition <templates directory> <tesseract executable> <image.png>...";
    let mut args = env::args_os().skip(1);
    let templates = args.next().ok_or(usage)?;
    let tesseract = args.next().ok_or(usage)?;
    let first = args.next().ok_or(usage)?;
    let recognizer = Recognizer::load(Path::new(&templates), tesseract)?;
    println!("画像\t終局\t種別\t段位・ポイント");
    for image in std::iter::once(first).chain(args) {
        let path = Path::new(&image);
        let reading = recognizer.read_file(path)?;
        let mode = match reading.match_mode {
            Some(MatchMode::ThreePlayer) => "三麻",
            Some(MatchMode::FourPlayer) => "四麻",
            None => "未確定",
        };
        print!(
            "{}\t{}\t{mode}\t",
            path.display(),
            if reading.is_result_screen {
                "はい"
            } else {
                "いいえ"
            }
        );
        if let Some(rank) = reading.rank {
            println!("{}{} {}/{}", rank.tier, rank.stars, rank.points, rank.limit);
        } else {
            println!("未確定");
        }
    }
    Ok(())
}
