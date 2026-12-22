use std::path::Path;

use image::{Rgb, RgbImage};

use crate::geometry::Geometry;
use crate::{MatchMode, Result};

// Crop only 三人 / 四人, excluding the room and 東 / 南 labels.
const WIDTH: usize = 82;
const HEIGHT: usize = 48;
const HORIZONTAL_TOLERANCE: usize = 12;
const VERTICAL_TOLERANCE: usize = 2;
const SAMPLE_WIDTH: usize = WIDTH + 2 * HORIZONTAL_TOLERANCE;
const SAMPLE_HEIGHT: usize = HEIGHT + 2 * VERTICAL_TOLERANCE;
const LEFT: usize = 245 - HORIZONTAL_TOLERANCE;
const TOP: usize = 296 - VERTICAL_TOLERANCE;
const LABEL_MASK: u128 = (1 << WIDTH) - 1;

pub struct ModeLabels {
    three: Label,
    four: Label,
}

struct Label {
    rows: [u128; HEIGHT],
    ink: u32,
}

impl ModeLabels {
    pub fn load(path: &Path) -> Result<Self> {
        let labels = path.join("match-mode");
        Ok(Self {
            three: Label::load(&labels.join("three-player.png"))?,
            four: Label::load(&labels.join("four-player.png"))?,
        })
    }

    pub fn read(
        &self,
        frame: &RgbImage,
        geometry: Geometry,
        result_screen: bool,
    ) -> Option<MatchMode> {
        // The table UI is dimmed to roughly 30% on the result screen.
        let (red, red_green, green_blue) = if result_screen {
            (44, 4, 8)
        } else {
            (145, 14, 25)
        };
        let mut samples = [0_u128; SAMPLE_HEIGHT];
        for (y, row) in samples.iter_mut().enumerate() {
            for x in 0..SAMPLE_WIDTH {
                let pixel = geometry.sample(frame, (LEFT + x) as f64, (TOP + y) as f64)?;
                if is_gold(pixel, red, red_green, green_blue) {
                    *row |= 1 << x;
                }
            }
        }

        let (three, four) = self.best_distances(&samples);
        if three <= 0.24 && four - three >= 0.10 {
            Some(MatchMode::ThreePlayer)
        } else if four <= 0.24 && three - four >= 0.10 {
            Some(MatchMode::FourPlayer)
        } else {
            None
        }
    }

    fn best_distances(&self, samples: &[u128; SAMPLE_HEIGHT]) -> (f64, f64) {
        let (mut three, mut four) = (1.0_f64, 1.0_f64);
        for rows in samples.windows(HEIGHT) {
            for dx in 0..=2 * HORIZONTAL_TOLERANCE {
                let (mut ink, mut three_diff, mut four_diff) = (0, 0, 0);
                for (y, row) in rows.iter().enumerate() {
                    let actual = (row >> dx) & LABEL_MASK;
                    ink += actual.count_ones();
                    three_diff += (actual ^ self.three.rows[y]).count_ones();
                    four_diff += (actual ^ self.four.rows[y]).count_ones();
                }
                // Background agreement is not evidence: normalize by total ink only.
                three = three.min(ink_distance(three_diff, ink + self.three.ink));
                four = four.min(ink_distance(four_diff, ink + self.four.ink));
            }
        }
        (three, four)
    }
}

impl Label {
    fn load(path: &Path) -> Result<Self> {
        let image = image::open(path)?.into_rgb8();
        if image.dimensions() != (WIDTH as u32, HEIGHT as u32) {
            return Err(format!("unexpected match label template size: {}", path.display()).into());
        }
        let mut rows = [0_u128; HEIGHT];
        let mut ink = 0;
        for (x, y, pixel) in image.enumerate_pixels() {
            if is_gold(*pixel, 145, 14, 25) {
                rows[y as usize] |= 1 << x;
                ink += 1;
            }
        }
        Ok(Self { rows, ink })
    }
}

fn ink_distance(different: u32, ink: u32) -> f64 {
    if ink == 0 {
        1.0
    } else {
        f64::from(different) / f64::from(ink)
    }
}

fn is_gold(Rgb([r, g, b]): Rgb<u8>, red: u8, red_green: u8, green_blue: u8) -> bool {
    r >= red && r.saturating_sub(g) >= red_green && g.saturating_sub(b) >= green_blue
}
