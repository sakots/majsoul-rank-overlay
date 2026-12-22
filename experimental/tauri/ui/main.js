"use strict";
const invoke = window.__TAURI__?.core.invoke;
const windowsList = document.querySelector("#windows");
const status = document.querySelector("#status");
const preview = document.querySelector("#preview");
const refreshButton = document.querySelector("#refresh");
const stopButton = document.querySelector("#stop");
const tesseract = document.querySelector("#tesseract");
const matchMode = document.querySelector("#match-mode");
const recognitionStatus = document.querySelector("#recognition-status");
let session = null;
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

async function run(action) {
  if (busy) return;
  busy = true;
  refreshButton.disabled = stopButton.disabled = tesseract.disabled = matchMode.disabled = true;
  try { await action(); }
  catch (error) { status.textContent = String(error); }
  finally {
    busy = false;
    refreshButton.disabled = false;
    stopButton.disabled = session === null;
    tesseract.disabled = session !== null;
    matchMode.disabled = false;
  }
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
      status.textContent = `キャプチャを開始しています: ${window.title}`;
      await invoke("start_capture", { id: window.id, tesseract: tesseract.value, mode: matchMode.value });
      session = { ...window, mode: matchMode.value };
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
    stopButton.disabled = true;
    if (!busy) tesseract.disabled = false;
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
  matchMode.addEventListener("change", () => {
    const target = session;
    if (target === null) return;
    run(async () => {
      const mode = matchMode.value;
      try {
        await invoke("set_match_mode", { mode });
        if (session === target) target.mode = mode;
      } catch (error) {
        if (session === target) matchMode.value = target.mode;
        throw error;
      }
    });
  });
  run(async () => {
    const paths = await invoke("output_paths");
    tesseract.value = paths.tesseract;
    document.querySelector("#three-path").textContent = paths.three;
    document.querySelector("#four-path").textContent = paths.four;
    document.querySelector("#obs-paths").hidden = false;
    await refresh();
  });
} else {
  refreshButton.disabled = tesseract.disabled = matchMode.disabled = true;
  status.textContent = "キャプチャには Windows 上で起動した Tauri 開発版が必要です。";
}
