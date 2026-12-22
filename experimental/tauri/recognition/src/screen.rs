use std::{io, path::Path};

use image::RgbImage;

use crate::geometry::{Geometry, REFERENCE_VIEWPORT, Rect};

const TITLE: Rect = Rect::new(1200, 125, 146, 80);
const CONFIRM: Rect = Rect::new(2180, 1320, 315, 90);
const TITLE_ERROR: f64 = 0.22;
const TITLE_LIMIT: usize = (TITLE.w as f64 * TITLE.h as f64 * TITLE_ERROR * TITLE_ERROR) as usize;
const CONFIRM_ERROR: f64 = 0.10;
const CONFIRM_LIMIT: u64 =
    (3.0 * 255.0 * 255.0 * CONFIRM.w as f64 * CONFIRM.h as f64 * CONFIRM_ERROR * CONFIRM_ERROR)
        as u64;

pub(crate) struct ScreenTemplate {
    title: Vec<bool>,
    confirm: RgbImage,
}

impl ScreenTemplate {
    pub fn load(path: &Path) -> crate::Result<Self> {
        let path = path.join("result-screen.png");
        let frame = image::open(&path)?.into_rgb8();
        let load = |rect| {
            Geometry::TEMPLATE.patch(&frame, rect).ok_or_else(|| {
                io::Error::new(
                    io::ErrorKind::InvalidData,
                    format!(
                        "Result-screen template does not contain its expected regions: {}",
                        path.display()
                    ),
                )
            })
        };
        Ok(Self {
            title: title_mask(&load(TITLE)?),
            confirm: load(CONFIRM)?,
        })
    }

    pub fn align(&self, frame: &RgbImage, geometry: Geometry) -> Option<Geometry> {
        if let Some(title) = geometry.patch(frame, TITLE) {
            let mask = title_mask(&title);
            if self.title_mismatches(&mask, TITLE.w as usize, (0, 0), 1, TITLE_LIMIT) <= TITLE_LIMIT
                && self.has_confirm(frame, geometry)
            {
                return Some(geometry);
            }
        }
        if let Some(aligned) = self.align_to_title(frame, geometry) {
            if self.has_confirm(frame, aligned) {
                return Some(aligned);
            }
        }
        self.align_centered_result(frame, geometry)
    }

    fn has_confirm(&self, frame: &RgbImage, geometry: Geometry) -> bool {
        let Some(actual) = geometry.patch(frame, CONFIRM) else {
            return false;
        };
        let mut error = 0;
        for (&a, &b) in actual.as_raw().iter().zip(self.confirm.as_raw()) {
            let difference = i32::from(a) - i32::from(b);
            error += (difference * difference) as u64;
            if error > CONFIRM_LIMIT {
                return false;
            }
        }
        true
    }

    fn align_centered_result(&self, frame: &RgbImage, geometry: Geometry) -> Option<Geometry> {
        let header = geometry.center_at_height_scale();
        let Some(panel) = geometry.center_at_width_scale() else {
            // On wide viewports, the title and result panel both scale with height.
            if header.reference().w <= geometry.reference().w {
                return None;
            }
            let aligned = self.align_to_title(frame, header)?;
            return self.has_confirm(frame, aligned).then_some(aligned);
        };

        // In tall windows, only the title scales with height. The panel scales with width.
        let aligned_title = self.align_to_title(frame, header)?;
        let dx = header.reference().x - aligned_title.reference().x;
        let panel_dx = (f64::from(dx) * f64::from(panel.reference().w)
            / f64::from(header.reference().w))
        .round_ties_even() as i32;
        let panel = panel.offset_by(panel_dx, 0);
        self.has_confirm(frame, panel).then_some(panel)
    }

    fn align_to_title(&self, frame: &RgbImage, geometry: Geometry) -> Option<Geometry> {
        const SEARCH_STEP: usize = 2;
        const SAMPLE_STEP: usize = 4;
        const DX: u32 = REFERENCE_VIEWPORT.w / 12;
        const DY: u32 = REFERENCE_VIEWPORT.h / 12;
        let neighborhood = Rect::new(
            TITLE.x - DX as i32,
            TITLE.y - DY as i32,
            TITLE.w + 2 * DX,
            TITLE.h + 2 * DY,
        );
        let search = geometry.within_reference(neighborhood)?;
        let max_x = search.w.checked_sub(TITLE.w)? as usize;
        let max_y = search.h.checked_sub(TITLE.h)? as usize;
        let stride = search.w as usize;
        let mask = title_mask(&geometry.patch(frame, search)?);

        // Find a promising position using a sparse grid, then check nearby pixels at full resolution.
        let sampled_pixels =
            (TITLE.w as usize).div_ceil(SAMPLE_STEP) * (TITLE.h as usize).div_ceil(SAMPLE_STEP);
        let coarse_limit = (sampled_pixels as f64 * 2.0 * TITLE_ERROR * TITLE_ERROR) as usize;
        let mut best = (0, 0);
        let mut best_error = coarse_limit + 1;
        for y in (0..=max_y).step_by(SEARCH_STEP) {
            for x in (0..=max_x).step_by(SEARCH_STEP) {
                let error =
                    self.title_mismatches(&mask, stride, (x, y), SAMPLE_STEP, best_error - 1);
                if error < best_error {
                    best = (x, y);
                    best_error = error;
                    if error == 0 {
                        break;
                    }
                }
            }
            if best_error == 0 {
                break;
            }
        }
        if best_error > coarse_limit {
            return None;
        }

        let (x, y) = best;
        let margin = SEARCH_STEP - 1;
        best_error = TITLE_LIMIT + 1;
        for y in y.saturating_sub(margin)..=(y + margin).min(max_y) {
            for x in x.saturating_sub(margin)..=(x + margin).min(max_x) {
                let error =
                    self.title_mismatches(&mask, stride, (x, y), 1, best_error.saturating_sub(1));
                if error < best_error {
                    best = (x, y);
                    best_error = error;
                }
            }
        }
        (best_error <= TITLE_LIMIT).then(|| {
            geometry.offset_by(
                search.x + best.0 as i32 - TITLE.x,
                search.y + best.1 as i32 - TITLE.y,
            )
        })
    }

    fn title_mismatches(
        &self,
        mask: &[bool],
        stride: usize,
        (left, top): (usize, usize),
        step: usize,
        limit: usize,
    ) -> usize {
        let width = TITLE.w as usize;
        let mut error = 0;
        for y in (0..TITLE.h as usize).step_by(step) {
            let start = (top + y) * stride + left;
            let actual = &mask[start..start + width];
            let expected = &self.title[y * width..(y + 1) * width];
            for (&a, &b) in actual.iter().zip(expected).step_by(step) {
                if a != b {
                    error += 1;
                    if error > limit {
                        return error;
                    }
                }
            }
        }
        error
    }
}

fn title_mask(patch: &RgbImage) -> Vec<bool> {
    patch
        .pixels()
        .map(|pixel| pixel.0.iter().all(|&c| c >= 184))
        .collect()
}
