use std::{collections::HashMap, ffi::c_void, sync::Mutex};

use serde::Deserialize;
use windows::Win32::{
    Foundation::{HWND, RECT},
    Graphics::Dwm::{
        DWM_THUMBNAIL_PROPERTIES, DWM_TNP_RECTDESTINATION, DWM_TNP_VISIBLE,
        DwmQueryThumbnailSourceSize, DwmRegisterThumbnail, DwmUnregisterThumbnail,
        DwmUpdateThumbnailProperties,
    },
};

/// A list slot in physical pixels relative to the main window's client area.
#[derive(Deserialize)]
pub struct Slot {
    id: String,
    x: i32,
    y: i32,
    width: i32,
    height: i32,
}

/// DWM composes the source window into our window; the app never reads its pixels.
struct Thumbnail {
    handle: isize,
    destination: Option<RECT>,
}

impl Thumbnail {
    fn register(owner: HWND, source: HWND) -> Option<Self> {
        let handle = unsafe { DwmRegisterThumbnail(owner, source) }.ok()?;
        Some(Self {
            handle,
            destination: None,
        })
    }

    /// Returns false once the source window is gone.
    fn show_in(&mut self, slot: &Slot) -> bool {
        let Ok(source) = (unsafe { DwmQueryThumbnailSourceSize(self.handle) }) else {
            return false;
        };
        if source.cx <= 0 || source.cy <= 0 {
            return false;
        }
        let scale = f64::min(
            f64::from(slot.width) / f64::from(source.cx),
            f64::from(slot.height) / f64::from(source.cy),
        );
        let width = ((f64::from(source.cx) * scale).round() as i32).clamp(1, slot.width);
        let height = ((f64::from(source.cy) * scale).round() as i32).clamp(1, slot.height);
        let left = slot.x + (slot.width - width) / 2;
        let top = slot.y + (slot.height - height) / 2;
        let destination = RECT {
            left,
            top,
            right: left + width,
            bottom: top + height,
        };
        if self.destination == Some(destination) {
            return true;
        }
        let properties = DWM_THUMBNAIL_PROPERTIES {
            dwFlags: DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE,
            rcDestination: destination,
            fVisible: true.into(),
            ..Default::default()
        };
        let updated = unsafe { DwmUpdateThumbnailProperties(self.handle, &properties) }.is_ok();
        if updated {
            self.destination = Some(destination);
        }
        updated
    }
}

impl Drop for Thumbnail {
    fn drop(&mut self) {
        let _ = unsafe { DwmUnregisterThumbnail(self.handle) };
    }
}

#[derive(Default)]
pub struct Thumbnails(Mutex<HashMap<String, Thumbnail>>);

impl Thumbnails {
    /// Shows exactly `slots`; any other thumbnail is unregistered. `sources`
    /// resolves window IDs and is called only when a new ID appears.
    pub fn show(
        &self,
        owner: *mut c_void,
        slots: &[Slot],
        sources: impl FnOnce() -> Result<HashMap<String, *mut c_void>, String>,
    ) -> Result<(), String> {
        let mut shown = self
            .0
            .lock()
            .map_err(|_| "サムネイルの状態を取得できません。")?;
        let slots: Vec<&Slot> = slots
            .iter()
            .filter(|slot| slot.width > 0 && slot.height > 0)
            .collect();
        shown.retain(|id, _| slots.iter().any(|slot| &slot.id == id));
        let mut sources = Some(sources);
        let mut resolved = HashMap::new();
        for slot in slots {
            if !shown.contains_key(&slot.id) {
                if let Some(sources) = sources.take() {
                    resolved = sources()?;
                }
                let Some(thumbnail) = resolved
                    .get(&slot.id)
                    .and_then(|&source| Thumbnail::register(HWND(owner), HWND(source)))
                else {
                    continue;
                };
                shown.insert(slot.id.clone(), thumbnail);
            }
            if shown
                .get_mut(&slot.id)
                .is_some_and(|thumbnail| !thumbnail.show_in(slot))
            {
                shown.remove(&slot.id);
            }
        }
        Ok(())
    }
}
