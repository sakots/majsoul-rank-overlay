"use strict";
const invoke = window.__TAURI__?.core.invoke;
const windowsList = document.querySelector("#windows");
const status = document.querySelector("#status");
const preview = document.querySelector("#preview");
const refreshButton = document.querySelector("#refresh");
const stopButton = document.querySelector("#stop");
const saveCaptureButton = document.querySelector("#save-capture");
const settingsForm = document.querySelector("#settings");
const settingsFields = settingsForm.querySelector("fieldset");
const tesseract = document.querySelector("#tesseract");
const installTesseractButton = document.querySelector("#install-tesseract");
const threePath = document.querySelector("#three-path");
const fourPath = document.querySelector("#four-path");
const matchMode = document.querySelector("#match-mode");
const correctionForm = document.querySelector("#correction");
const correctionFields = correctionForm.querySelector("fieldset");
const correctionMode = document.querySelector("#correction-mode");
const correctionText = document.querySelector("#correction-text");
const recognitionStatus = document.querySelector("#recognition-status");
let session = null;
let thumbnailRequest = 0;
let shownSlots = "";
let saved = null;
let previewUrl;
let busy = false;

function clearPreview() {
  session = null;
  recognitionStatus.textContent = "";
  preview.hidden = true;
  preview.removeAttribute("src");
  if (previewUrl) URL.revokeObjectURL(previewUrl);
  previewUrl = undefined;
}

function setControls(enabled) {
  refreshButton.disabled = matchMode.disabled = correctionFields.disabled = !enabled;
  stopButton.disabled = saveCaptureButton.disabled = !enabled || session === null;
  // Settings can only change while nothing is captured.
  settingsFields.disabled = !enabled || session !== null;
}

async function run(action) {
  if (busy) return;
  busy = true;
  setControls(false);
  try { await action(); }
  catch (error) { status.textContent = String(error); }
  finally {
    busy = false;
    setControls(true);
  }
}

function showSettings(settings) {
  saved = settings;
  tesseract.value = settings.tesseract;
  threePath.value = settings.three;
  fourPath.value = settings.four;
  matchMode.value = settings.mode;
}

function settingsChanged() {
  return tesseract.value.trim() !== saved.tesseract || threePath.value !== saved.three || fourPath.value !== saved.four;
}

async function saveSettings() {
  showSettings(await invoke("save_settings", { tesseract: tesseract.value, three: threePath.value, four: fourPath.value }));
}

// Slots fully visible inside the list, in physical pixels of the window's client area.
function thumbnailSlots() {
  const scale = window.devicePixelRatio;
  const list = windowsList.getBoundingClientRect();
  const left = Math.max(list.left + windowsList.clientLeft, 0);
  const top = Math.max(list.top + windowsList.clientTop, 0);
  const right = Math.min(list.left + windowsList.clientLeft + windowsList.clientWidth, window.innerWidth);
  const bottom = Math.min(list.top + windowsList.clientTop + windowsList.clientHeight, window.innerHeight);
  const slots = [];
  for (const slot of windowsList.querySelectorAll(".thumbnail")) {
    const rect = slot.getBoundingClientRect();
    if (rect.width <= 0 || rect.left < left || rect.top < top || rect.right > right || rect.bottom > bottom) continue;
    const x = Math.round(rect.left * scale);
    const y = Math.round(rect.top * scale);
    slots.push({ id: slot.dataset.id, x, y, width: Math.round(rect.right * scale) - x, height: Math.round(rect.bottom * scale) - y });
  }
  return slots;
}

function updateThumbnails() {
  if (thumbnailRequest) return;
  thumbnailRequest = requestAnimationFrame(async () => {
    thumbnailRequest = 0;
    const slots = thumbnailSlots();
    const key = JSON.stringify(slots);
    if (key === shownSlots) return;
    shownSlots = key;
    try { await invoke("show_thumbnails", { slots }); }
    catch (error) { shownSlots = ""; status.textContent = String(error); }
  });
}

function shortTitle(title) {
  const characters = Array.from(title);
  return characters.length > 40 ? `${characters.slice(0, 39).join("")}…` : title;
}

async function refresh() {
  const windows = await invoke("list_windows");
  windowsList.replaceChildren();
  // Re-register every thumbnail; window IDs may now point at new windows.
  shownSlots = "";
  await invoke("show_thumbnails", { slots: [] });
  for (const window of windows) {
    const item = document.createElement("li");
    const button = document.createElement("button");
    const thumbnail = document.createElement("span");
    thumbnail.className = "thumbnail";
    thumbnail.dataset.id = window.id;
    const title = document.createElement("span");
    title.className = "window-title";
    title.textContent = window.title;
    button.title = window.title;
    button.append(thumbnail, title);
    button.addEventListener("click", () => run(async () => {
      clearPreview();
      if (settingsChanged()) await saveSettings();
      status.textContent = `キャプチャを開始しています: ${shortTitle(window.title)}`;
      await invoke("start_capture", { id: window.id });
      session = { ...window };
      poll(session);
    }));
    item.append(button);
    windowsList.append(item);
  }
  updateThumbnails();
  if (session === null) status.textContent = windows.length ? "一覧からキャプチャ対象を選択してください。" : "選べるウィンドウがありません。";
}

async function poll(target) {
  if (session !== target) return;
  try {
    const frame = await invoke("preview_frame");
    if (session !== target) return;
    if (frame.byteLength) {
      const previous = previewUrl;
      previewUrl = URL.createObjectURL(new Blob([frame], { type: "image/jpeg" }));
      preview.src = previewUrl;
      preview.hidden = false;
      if (previous) URL.revokeObjectURL(previous);
      status.textContent = `キャプチャ中: ${shortTitle(target.title)}`;
    }
    const message = await invoke("recognition_status").catch(String);
    if (session !== target) return;
    if (recognitionStatus.textContent !== message) recognitionStatus.textContent = message;
    setTimeout(() => poll(target), 200);
  } catch (error) {
    if (session !== target) return;
    clearPreview();
    if (!busy) setControls(true);
    status.textContent = String(error);
  }
}

if (invoke) {
  refreshButton.addEventListener("click", () => run(refresh));
  windowsList.addEventListener("scroll", updateThumbnails, { passive: true });
  window.addEventListener("scroll", updateThumbnails, { passive: true });
  window.addEventListener("resize", updateThumbnails);
  new ResizeObserver(updateThumbnails).observe(document.body);
  stopButton.addEventListener("click", () => run(async () => {
    clearPreview();
    await invoke("stop_capture");
    status.textContent = "キャプチャを停止しました。";
  }));
  saveCaptureButton.addEventListener("click", () => run(async () => {
    const path = await invoke("save_capture");
    status.textContent = `キャプチャ画像を保存しました: ${path}`;
  }));
  settingsForm.addEventListener("submit", (event) => {
    event.preventDefault();
    run(async () => {
      await saveSettings();
      status.textContent = "設定を保存しました。";
    });
  });
  matchMode.addEventListener("change", () => run(async () => {
    const mode = matchMode.value;
    try {
      await invoke("set_match_mode", { mode });
      saved.mode = mode;
    } catch (error) {
      matchMode.value = saved.mode;
      throw error;
    }
  }));
  installTesseractButton.addEventListener("click", () => run(async () => {
    status.textContent = "Tesseractを確認しています。未導入ならWinGetのインストール画面に従ってください。";
    tesseract.value = await invoke("install_tesseract", { tesseract: tesseract.value });
    status.textContent = "Tesseractと英語データを確認しました。「設定を保存」を押してください。";
  }));
  correctionForm.addEventListener("submit", (event) => {
    event.preventDefault();
    run(async () => {
      const path = await invoke("correct_output", { mode: correctionMode.value, text: correctionText.value });
      status.textContent = `手動修正を保存しました: ${path}`;
    });
  });
  run(async () => {
    const view = await invoke("load_settings");
    showSettings(view.settings);
    tesseract.placeholder = `空欄なら自動検出: ${view.detectedTesseract}`;
    await refresh();
    if (view.warning) status.textContent = view.warning;
  });
} else {
  setControls(false);
  status.textContent = "キャプチャには Windows 上で起動した Tauri 開発版が必要です。";
}
