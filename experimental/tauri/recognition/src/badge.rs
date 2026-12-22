use std::path::Path;

use image::{RgbImage, RgbaImage};

use crate::geometry::{Geometry, Rect};
use crate::{MatchMode, Result};

const EMBLEM_WIDTH: u32 = 323;
const EMBLEM_HEIGHT: u32 = 320;
const OUTLINE_TOLERANCE: u32 = 3;
const TIERS: [(&str, &str, [u32; 3]); 5] = [
    ("novice", "初心", [20, 80, 200]),
    ("adept", "雀士", [600, 800, 1000]),
    ("expert", "雀傑", [1200, 1400, 2000]),
    ("master", "雀豪", [2800, 3200, 3600]),
    ("saint", "雀聖", [4000, 6000, 9000]),
];

pub struct BadgeTemplates {
    tiers: Vec<TierTemplate>,
}

pub struct BadgeReading {
    pub tier: &'static str,
    pub stars: u8,
    pub limit: u32,
    pub mode: Option<MatchMode>,
}

struct TierTemplate {
    name: &'static str,
    limits: [u32; 3],
    outline: Vec<(u32, u32)>,
    three: Vec<ShapePoint>,
    four: Vec<ShapePoint>,
}

struct ShapePoint {
    x: u32,
    y: u32,
    color: [u8; 3],
}

impl BadgeTemplates {
    pub fn load(path: &Path) -> Result<Self> {
        let rank = path.join("rank");
        let mut tiers = Vec::with_capacity(TIERS.len());
        for (file, name, limits) in TIERS {
            let file = format!("{file}.png");
            let three = load_icon(&rank.join("3players").join(&file))?;
            let four = load_icon(&rank.join("4players").join(&file))?;
            // The lower character distinguishes the tiers and is shared by both modes.
            let mut outline = Vec::new();
            for y in (115..229).step_by(2) {
                for x in (34..232).step_by(2) {
                    let [r, g, b, a] = four.get_pixel(x, y).0;
                    if a >= 240 && r >= 224 && g >= 224 && b >= 224 {
                        outline.push(emblem_position(&four, x, y));
                    }
                }
            }
            tiers.push(TierTemplate {
                name,
                limits,
                outline,
                three: shape_points(&three, &four),
                four: shape_points(&four, &three),
            });
        }
        Ok(Self { tiers })
    }

    pub fn read(&self, frame: &RgbImage, geometry: Geometry) -> Option<BadgeReading> {
        if !lit_star(frame, geometry, Rect::new(1733, 912, 13, 13))? {
            return None;
        }
        let second = lit_star(frame, geometry, Rect::new(1667, 870, 13, 13))?;
        let third = lit_star(frame, geometry, Rect::new(1601, 773, 13, 13))?;
        if third && !second {
            return None;
        }
        let stars = 1 + u8::from(second) + u8::from(third);

        let emblem = geometry.patch(frame, Rect::new(1671, 588, EMBLEM_WIDTH, EMBLEM_HEIGHT))?;
        let mut best = None;
        let mut best_match = 0.0_f64;
        let mut next_match = 0.0_f64;
        for tier in &self.tiers {
            if tier.outline.is_empty() {
                continue;
            }
            let hits = tier
                .outline
                .iter()
                .filter(|&&(x, y)| has_light_outline(&emblem, x, y))
                .count();
            let score = hits as f64 / tier.outline.len() as f64;
            if score > best_match {
                next_match = best_match;
                best_match = score;
                best = Some(tier);
            } else {
                next_match = next_match.max(score);
            }
        }
        let best = best?;
        if best_match < 0.90 || best_match - next_match < 0.10 {
            return None;
        }

        Some(BadgeReading {
            tier: best.name,
            stars,
            limit: best.limits[usize::from(stars - 1)],
            mode: shape_mode(&emblem, &best.three, &best.four),
        })
    }
}

fn load_icon(path: &Path) -> Result<RgbaImage> {
    let icon = image::open(path)?.into_rgba8();
    if icon.dimensions() != (256, 256) {
        return Err(format!("unexpected rank icon size: {}", path.display()).into());
    }
    Ok(icon)
}

fn emblem_position(icon: &RgbaImage, x: u32, y: u32) -> (u32, u32) {
    (
        x * EMBLEM_WIDTH / icon.width(),
        y * EMBLEM_HEIGHT / icon.height(),
    )
}

fn shape_points(icon: &RgbaImage, other: &RgbaImage) -> Vec<ShapePoint> {
    let mut points = Vec::new();
    // Use opaque interior pixels only where the other badge is transparent nearby.
    for y in (8..icon.height() - 8).step_by(5) {
        for x in (8..icon.width() - 8).step_by(5) {
            let [r, g, b, a] = icon.get_pixel(x, y).0;
            if a < 250 {
                continue;
            }
            let exclusive = [y - 4, y, y + 4].into_iter().all(|sy| {
                [x - 4, x, x + 4]
                    .into_iter()
                    .all(|sx| other.get_pixel(sx, sy).0[3] <= 20)
            });
            if exclusive {
                let (x, y) = emblem_position(icon, x, y);
                points.push(ShapePoint {
                    x,
                    y,
                    color: [r, g, b],
                });
            }
        }
    }
    points
}

fn shape_mode(emblem: &RgbImage, three: &[ShapePoint], four: &[ShapePoint]) -> Option<MatchMode> {
    if three.is_empty() || four.is_empty() {
        return None;
    }
    let three = shape_match(emblem, three);
    let four = shape_match(emblem, four);
    if three >= 0.48 && three - four >= 0.25 {
        Some(MatchMode::ThreePlayer)
    } else if four >= 0.48 && four - three >= 0.25 {
        Some(MatchMode::FourPlayer)
    } else {
        None
    }
}

fn shape_match(emblem: &RgbImage, shape: &[ShapePoint]) -> f64 {
    let hits = shape
        .iter()
        .filter(|point| {
            let [r, g, b] = emblem.get_pixel(point.x, point.y).0;
            let [er, eg, eb] = point.color;
            u16::from(r.abs_diff(er)) + u16::from(g.abs_diff(eg)) + u16::from(b.abs_diff(eb)) <= 60
        })
        .count();
    hits as f64 / shape.len() as f64
}

fn has_light_outline(emblem: &RgbImage, x: u32, y: u32) -> bool {
    let d = OUTLINE_TOLERANCE;
    [y - d, y, y + d].into_iter().any(|sy| {
        [x - d, x, x + d].into_iter().any(|sx| {
            let [r, g, b] = emblem.get_pixel(sx, sy).0;
            r >= 190 && g >= 190 && b >= 190
        })
    })
}

fn lit_star(frame: &RgbImage, geometry: Geometry, region: Rect) -> Option<bool> {
    let star = geometry.patch(frame, region)?;
    let lit = star
        .pixels()
        .filter(|pixel| {
            let [r, g, b] = pixel.0;
            r >= 170 && g >= 100 && r.saturating_sub(b) >= 65
        })
        .count();
    Some(lit > (star.width() * star.height() / 2) as usize)
}
