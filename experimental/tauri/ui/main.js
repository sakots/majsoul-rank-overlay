"use strict";
const invoke = window.__TAURI__?.core.invoke;
const windowsList = document.querySelector("#windows");
const status = document.querySelector("#status");
const preview = document.querySelector("#preview");
const refreshButton = document.querySelector("#refresh");
const stopButton = document.querySelector("#stop");
let session = null;
let previewUrl;
let busy = false;

function clearPreview() {
  session = null;
  preview.hidden = true;
  preview.removeAttribute("src");
  if (previewUrl) URL.revokeObjectURL(previewUrl);
  previewUrl = undefined;
}

async function run(action) {
  if (busy) return;
  busy = true;
  refreshButton.disabled = stopButton.disabled = true;
  try { await action(); }
  catch (error) { status.textContent = String(error); }
  finally {
    busy = false;
    refreshButton.disabled = false;
    stopButton.disabled = session === null;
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
    setTimeout(() => poll(target), 200);
  } catch (error) {
    if (session !== target) return;
    clearPreview();
    stopButton.disabled = true;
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
  run(refresh);
} else {
  refreshButton.disabled = true;
  status.textContent = "キャプチャには Windows 上で起動した Tauri 開発版が必要です。";
}
