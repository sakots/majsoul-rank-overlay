mod badge;
mod geometry;
mod mode;
mod ocr;
mod screen;

use std::{
    ffi::{OsStr, OsString},
    path::Path,
};

use image::RgbImage;

use crate::{badge::BadgeTemplates, geometry::Geometry, mode::ModeLabels, screen::ScreenTemplate};

pub type Result<T, E = Box<dyn std::error::Error>> = std::result::Result<T, E>;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum MatchMode {
    ThreePlayer,
    FourPlayer,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct RankResult {
    pub tier: &'static str,
    pub stars: u8,
    pub points: u32,
    pub limit: u32,
}

#[derive(Debug, Default, PartialEq, Eq)]
pub struct FrameReading {
    pub is_result_screen: bool,
    pub rank: Option<RankResult>,
    pub match_mode: Option<MatchMode>,
}

pub struct Recognizer {
    tesseract: OsString,
    screen: ScreenTemplate,
    badges: BadgeTemplates,
    labels: ModeLabels,
}

impl Recognizer {
    pub fn load(templates: &Path, tesseract: impl Into<OsString>) -> Result<Self> {
        Ok(Self {
            tesseract: tesseract.into(),
            screen: ScreenTemplate::load(templates)?,
            badges: BadgeTemplates::load(templates)?,
            labels: ModeLabels::load(templates)?,
        })
    }

    pub fn read_file(&self, path: &Path) -> Result<FrameReading> {
        let frame = image::open(path)
            .map_err(|error| format!("{}: {error}", path.display()))?
            .into_rgb8();
        self.read(&frame)
    }

    pub fn read(&self, frame: &RgbImage) -> Result<FrameReading> {
        if frame.width() == 0 || frame.height() == 0 {
            return Ok(FrameReading::default());
        }
        let capture_geometry = Geometry::detect(frame);
        let Some(aligned) = self.screen.align(frame, capture_geometry) else {
            return Ok(FrameReading::default());
        };
        let mut reading = FrameReading {
            is_result_screen: true,
            rank: None,
            match_mode: self.labels.read(frame, capture_geometry),
        };
        if let Some(badge) = self.badges.read(frame, aligned)
            && let Some(points) =
                ocr::read(OsStr::new(&self.tesseract), frame, aligned, badge.limit)?
        {
            reading.rank = Some(RankResult {
                tier: badge.tier,
                stars: badge.stars,
                points,
                limit: badge.limit,
            });
            reading.match_mode = reading.match_mode.or(badge.mode);
        }
        Ok(reading)
    }
}
