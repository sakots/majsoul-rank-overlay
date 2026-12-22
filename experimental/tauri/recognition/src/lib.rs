mod badge;
mod geometry;
mod mode;
mod ocr;
pub mod output;
mod screen;

use std::{ffi::OsString, path::Path};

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

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub struct LiveReading {
    pub is_result_screen: bool,
    pub rank: Option<RankResult>,
    pub label_mode: Option<MatchMode>,
    pub badge_mode: Option<MatchMode>,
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
        let reading = self.read_live(frame)?;
        Ok(FrameReading {
            is_result_screen: reading.is_result_screen,
            rank: reading.rank,
            match_mode: if reading.is_result_screen {
                reading.label_mode.or(reading.badge_mode)
            } else {
                None
            },
        })
    }

    /// Retain the source of each mode hint so live output can prefer in-play and result labels.
    pub fn read_live(&self, frame: &RgbImage) -> Result<LiveReading> {
        if frame.width() == 0 || frame.height() == 0 {
            return Ok(LiveReading::default());
        }
        let capture_geometry = Geometry::detect(frame);
        let aligned = self.screen.align(frame, capture_geometry);
        let mut reading = LiveReading {
            is_result_screen: aligned.is_some(),
            label_mode: self.labels.read(frame, capture_geometry, aligned.is_some()),
            ..LiveReading::default()
        };
        let Some(aligned) = aligned else {
            return Ok(reading);
        };
        if let Some(badge) = self.badges.read(frame, aligned)
            && let Some(points) =
                ocr::read(self.tesseract.as_os_str(), frame, aligned, badge.limit)?
        {
            reading.rank = Some(RankResult {
                tier: badge.tier,
                stars: badge.stars,
                points,
                limit: badge.limit,
            });
            reading.badge_mode = badge.mode;
        }
        Ok(reading)
    }
}
