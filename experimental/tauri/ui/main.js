"use strict";
const invoke = window.__TAURI__?.core.invoke;
const windowsList = document.querySelector("#windows");
const status = document.querySelector("#status");
const preview = document.querySelector("#preview");
const refreshButton = document.querySelector("#refresh");
const stopButton = document.querySelector("#stop");
const settingsForm = document.querySelector("#settings");
const settingsFields = settingsForm.querySelector("fieldset");
const tesseract = document.querySelector("#tesseract");
const threePath = document.querySelector("#three-path");
const fourPath = document.querySelector("#four-path");
const matchMode = document.querySelector("#match-mode");
const correctionForm = document.querySelector("#correction");
const correctionFields = correctionForm.querySelector("fieldset");
const correctionMode = document.querySelector("#correction-mode");
const correctionText = document.querySelector("#correction-text");
const recognitionStatus = document.querySelector("#recognition-status");
let session = null;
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
  stopButton.disabled = !enabled || session === null;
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

async function refresh() {
  const windows = await invoke("list_windows");
  windowsList.replaceChildren();
  for (const window of windows) {
    const item = document.createElement("li");
    const button = document.createElement("button");
    button.textContent = window.title;
    button.addEventListener("click", () => run(async () => {
      clearPreview();
      if (settingsChanged()) await saveSettings();
      status.textContent = `キャプチャを開始しています: ${window.title}`;
      await invoke("start_capture", { id: window.id });
      session = { ...window };
      poll(session);
    }));
    item.append(button);
    windowsList.append(item);
  }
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
      status.textContent = `キャプチャ中: ${target.title}`;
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
  stopButton.addEventListener("click", () => run(async () => {
    clearPreview();
    await invoke("stop_capture");
    status.textContent = "キャプチャを停止しました。";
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
