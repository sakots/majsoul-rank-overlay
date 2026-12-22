use std::{
    ffi::OsStr,
    io::Write,
    process::{Command, Stdio},
};

use image::{
    ExtendedColorType, GrayImage, ImageEncoder, Luma, RgbImage, codecs::png::PngEncoder, imageops,
};

use crate::{
    Result,
    geometry::{Geometry, Rect},
};

const POINTS: Rect = Rect::new(2128, 724, 242, 43);
const BORDER: u32 = 10;

pub(crate) fn read(
    tesseract: &OsStr,
    frame: &RgbImage,
    geometry: Geometry,
    limit: u32,
) -> Result<Option<u32>> {
    let Some(patch) = geometry.patch(frame, POINTS) else {
        return Ok(None);
    };
    let mut mask = GrayImage::from_pixel(POINTS.w + 2 * BORDER, POINTS.h + 2 * BORDER, Luma([255]));
    let mut has_ink = false;
    for (x, y, pixel) in patch.enumerate_pixels() {
        let [r, g, b] = pixel.0;
        if g > 128 && b > 128 && g.saturating_sub(r) >= 48 && b.saturating_sub(r) >= 48 {
            mask.put_pixel(x + BORDER, y + BORDER, Luma([0]));
            has_ink = true;
        }
    }
    if !has_ink {
        return Ok(None);
    }

    let line = imageops::resize(
        &mask,
        mask.width() * 2,
        mask.height() * 2,
        imageops::FilterType::CatmullRom,
    );
    let mut png = Vec::new();
    PngEncoder::new(&mut png).write_image(
        line.as_raw(),
        line.width(),
        line.height(),
        ExtendedColorType::L8,
    )?;
    for segmentation in ["7", "8"] {
        let text = recognize(tesseract, &png, segmentation)?;
        if let Some(points) = parse_points(&text, limit) {
            return Ok(Some(points));
        }
    }
    Ok(None)
}

fn parse_points(text: &str, limit: u32) -> Option<u32> {
    let (points, read_limit) = text.trim().split_once('/')?;
    if !points
        .bytes()
        .chain(read_limit.bytes())
        .all(|ch| ch.is_ascii_digit())
    {
        return None;
    }
    let points = points.parse::<u32>().ok()?;
    (read_limit.parse::<u32>().ok()? == limit && points < limit).then_some(points)
}

fn recognize(tesseract: &OsStr, png: &[u8], segmentation: &str) -> Result<String> {
    let mut command = Command::new(tesseract);
    // A GUI host has no console, so Windows would open one for every OCR run.
    #[cfg(windows)]
    std::os::windows::process::CommandExt::creation_flags(&mut command, 0x0800_0000);
    let mut child = command
        .args([
            "stdin",
            "stdout",
            "-l",
            "eng",
            "--psm",
            segmentation,
            "-c",
            "tessedit_char_whitelist=0123456789/",
        ])
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .map_err(|error| format!("could not start Tesseract ({tesseract:?}): {error}"))?;
    let write_result = child
        .stdin
        .take()
        .expect("piped Tesseract input")
        .write_all(png);
    let output = child.wait_with_output()?;
    if !output.status.success() {
        return Err(format!(
            "Tesseract failed ({}): {}",
            output.status,
            String::from_utf8_lossy(&output.stderr).trim()
        )
        .into());
    }
    write_result?;
    Ok(String::from_utf8(output.stdout)?)
}
