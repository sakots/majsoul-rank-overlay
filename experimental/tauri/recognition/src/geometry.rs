use image::{GenericImageView, Rgb, RgbImage};

#[derive(Clone, Copy)]
pub(crate) struct Rect {
    pub x: i32,
    pub y: i32,
    pub w: u32,
    pub h: u32,
}

impl Rect {
    pub const fn new(x: i32, y: i32, w: u32, h: u32) -> Self {
        Self { x, y, w, h }
    }

    fn right(self) -> i32 {
        self.x + self.w as i32
    }

    fn bottom(self) -> i32 {
        self.y + self.h as i32
    }

    fn contains(self, rect: Self) -> bool {
        self.x <= rect.x
            && self.y <= rect.y
            && self.right() >= rect.right()
            && self.bottom() >= rect.bottom()
    }

    fn intersect(self, rect: Self) -> Option<Self> {
        let x = self.x.max(rect.x);
        let y = self.y.max(rect.y);
        let w = self.right().min(rect.right()) - x;
        let h = self.bottom().min(rect.bottom()) - y;
        (w > 0 && h > 0).then(|| Self::new(x, y, w as u32, h as u32))
    }
}

// Saved regions address the original screenshot, including its title bar.
const REFERENCE_WINDOW: Rect = Rect::new(0, 0, 2563, 1486);
pub(super) const REFERENCE_VIEWPORT: Rect = Rect::new(0, 45, 2563, 1439);
const EDGE_SAMPLES: u32 = 16;

#[derive(Clone, Copy)]
pub(crate) struct Geometry {
    viewport: Rect,
    reference: Rect,
}

impl Geometry {
    pub(super) const TEMPLATE: Self = Self {
        viewport: REFERENCE_WINDOW,
        reference: REFERENCE_WINDOW,
    };

    pub fn detect(frame: &RgbImage) -> Self {
        let bounds = Rect::new(0, 0, frame.width(), frame.height());
        let mut top = 0;
        let mut bottom = frame.height();
        if frame.width() == 0 || bottom == 0 {
            return Self {
                viewport: bounds,
                reference: REFERENCE_VIEWPORT,
            };
        }

        // The capture can include a differently colored border above the title bar.
        // Do not mistake a uniform scene for window chrome.
        let limit = bottom / 8;
        while top < limit && is_title_bar_row(frame, top) {
            top += 1;
        }
        if top == limit {
            top = 0;
        }
        while top < bottom && is_black_row(frame, top) {
            top += 1;
        }
        while bottom > top && is_black_row(frame, bottom - 1) {
            bottom -= 1;
        }
        if bottom == top {
            return Self {
                viewport: bounds,
                reference: REFERENCE_VIEWPORT,
            };
        }

        // Prefer the exact whole-window transform when resizing has blurred its edges.
        let window_scale = f64::from(frame.height()) / f64::from(REFERENCE_WINDOW.h);
        let edge_tolerance = 3.0;
        if top > 0
            && (f64::from(frame.width()) - f64::from(REFERENCE_WINDOW.w) * window_scale).abs()
                <= edge_tolerance
            && (f64::from(top) - f64::from(REFERENCE_VIEWPORT.y) * window_scale).abs()
                <= edge_tolerance
            && (f64::from(bottom) - f64::from(REFERENCE_VIEWPORT.bottom()) * window_scale).abs()
                <= edge_tolerance
        {
            return Self {
                viewport: bounds,
                reference: REFERENCE_WINDOW,
            };
        }

        let height = bottom - top;
        let width = (f64::from(height) * f64::from(REFERENCE_VIEWPORT.w)
            / f64::from(REFERENCE_VIEWPORT.h))
        .round_ties_even() as i32;
        let left = (frame.width() as i32 - width) / 2;
        let viewport = if left > 2
            && is_black_column(frame, left as u32 / 2, top, height)
            && is_black_column(frame, frame.width() - 1 - left as u32 / 2, top, height)
        {
            Rect::new(left, top as i32, width as u32, height)
        } else {
            Rect::new(0, top as i32, frame.width(), height)
        };
        Self {
            viewport,
            reference: REFERENCE_VIEWPORT,
        }
    }

    pub(super) fn within_reference(self, rect: Rect) -> Option<Rect> {
        self.reference.intersect(rect)
    }

    pub(super) fn offset_by(mut self, dx: i32, dy: i32) -> Self {
        self.reference.x -= dx;
        self.reference.y -= dy;
        self
    }

    pub(super) fn center_at_width_scale(mut self) -> Option<Self> {
        let height = (f64::from(self.viewport.h) * f64::from(self.reference.w)
            / f64::from(self.viewport.w))
        .round_ties_even() as u32;
        if height <= self.reference.h + 2 {
            return None;
        }
        self.reference.y -= ((height - self.reference.h) / 2) as i32;
        self.reference.h = height;
        Some(self)
    }

    pub(super) fn center_at_height_scale(mut self) -> Self {
        let width = (f64::from(self.viewport.w) * f64::from(self.reference.h)
            / f64::from(self.viewport.h))
        .round_ties_even() as u32;
        self.reference.x += (self.reference.w as i32 - width as i32) / 2;
        self.reference.w = width;
        self
    }

    pub(super) fn reference(self) -> Rect {
        self.reference
    }

    pub fn patch(self, frame: &RgbImage, rect: Rect) -> Option<RgbImage> {
        let viewport = self.viewport;
        let reference = self.reference;
        if viewport.w == 0 || viewport.h == 0 || !reference.contains(rect) {
            return None;
        }

        let left = viewport.x + rect.x - reference.x;
        let top = viewport.y + rect.y - reference.y;
        if viewport.w == reference.w && viewport.h == reference.h {
            let (left, top) = (left as u32, top as u32);
            return (left + rect.w <= frame.width() && top + rect.h <= frame.height())
                .then(|| frame.view(left, top, rect.w, rect.h).to_image());
        }

        let (sx, sy) = self.scales();
        Some(RgbImage::from_fn(rect.w, rect.h, |x, y| {
            let x = frame_center(
                f64::from(rect.x) + f64::from(x),
                reference.x,
                viewport.x,
                sx,
            );
            let y = frame_center(
                f64::from(rect.y) + f64::from(y),
                reference.y,
                viewport.y,
                sy,
            );
            let (x0, x1, wx) = linear_sample(x, viewport.x, viewport.right());
            let (y0, y1, wy) = linear_sample(y, viewport.y, viewport.bottom());
            let a = frame.get_pixel(x0, y0);
            let b = frame.get_pixel(x1, y0);
            let c = frame.get_pixel(x0, y1);
            let d = frame.get_pixel(x1, y1);
            Rgb(std::array::from_fn(|i| {
                let upper = lerp(f64::from(a[i]), f64::from(b[i]), wx);
                let lower = lerp(f64::from(c[i]), f64::from(d[i]), wx);
                lerp(upper, lower, wy).round() as u8
            }))
        }))
    }

    pub fn sample(self, frame: &RgbImage, x: f64, y: f64) -> Option<Rgb<u8>> {
        let (sx, sy) = self.scales();
        let x = (frame_center(x, self.reference.x, self.viewport.x, sx) + 0.5).floor();
        let y = (frame_center(y, self.reference.y, self.viewport.y, sy) + 0.5).floor();
        if x >= f64::from(self.viewport.x)
            && x < f64::from(self.viewport.right())
            && y >= f64::from(self.viewport.y)
            && y < f64::from(self.viewport.bottom())
        {
            frame.get_pixel_checked(x as u32, y as u32).copied()
        } else {
            None
        }
    }

    fn scales(self) -> (f64, f64) {
        (
            f64::from(self.viewport.w) / f64::from(self.reference.w),
            f64::from(self.viewport.h) / f64::from(self.reference.h),
        )
    }
}

fn frame_center(coord: f64, reference_start: i32, viewport_start: i32, scale: f64) -> f64 {
    // Reference and capture coordinates both index pixel centers.
    (coord - f64::from(reference_start) + 0.5) * scale + f64::from(viewport_start) - 0.5
}

fn linear_sample(center: f64, start: i32, end: i32) -> (u32, u32, f64) {
    let last = end - 1;
    let center = center.clamp(f64::from(start), f64::from(last));
    let low = center as u32;
    (low, (low + 1).min(last as u32), center - f64::from(low))
}

fn lerp(a: f64, b: f64, weight: f64) -> f64 {
    a + (b - a) * weight
}

fn is_title_bar_row(frame: &RgbImage, y: u32) -> bool {
    let center = frame.get_pixel(frame.width() / 2, y);
    let [r, g, b] = center.0;
    // Neutral dark chrome is distinct from colored padding; black is trimmed separately.
    if is_black(center) || (r < 96 && (r.abs_diff(g) > 8 || r.abs_diff(b) > 8)) {
        return false;
    }
    let mut mismatches = 0;
    for i in 1..EDGE_SAMPLES {
        let pixel = frame.get_pixel(i * frame.width() / EDGE_SAMPLES, y);
        if (0..3).any(|channel| pixel[channel].abs_diff(center[channel]) > 12) {
            mismatches += 1;
            if mismatches > 2 {
                return false;
            }
        }
    }
    true
}

fn is_black_row(frame: &RgbImage, y: u32) -> bool {
    (1..EDGE_SAMPLES).all(|i| is_black(frame.get_pixel(i * frame.width() / EDGE_SAMPLES, y)))
}

fn is_black_column(frame: &RgbImage, x: u32, top: u32, height: u32) -> bool {
    (1..EDGE_SAMPLES).all(|i| is_black(frame.get_pixel(x, top + i * height / EDGE_SAMPLES)))
}

fn is_black(pixel: &Rgb<u8>) -> bool {
    pixel.0.iter().all(|&channel| channel <= 4)
}
