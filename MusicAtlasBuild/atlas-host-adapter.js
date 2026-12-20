// This script is inlined at build time. Only the selected platform transport is enabled.
const atlasCache = (() => {
  if (!mobileHost) {
    try { return window.localStorage } catch {}
  }
  const memory = new Map();
  return {getItem:key => memory.get(key) ?? null, setItem:(key, value) => memory.set(key, String(value))};
})();

const atlasHost = (() => {
  if (!mobileHost) {
    const webview = window.chrome?.webview;
    return webview ? {
      postMessage:message => webview.postMessage({...message, v:1}),
      addEventListener:(type, listener) => webview.addEventListener(type, listener),
    } : null;
  }
  const bridge = window.HyAtlasNative;
  if (!bridge) return null;
  // Avoid IPC transaction limits. A transfer is ordered and belongs to exactly one document.
  const chunkSize = 32768, maxLength = 8 * 1024 * 1024;
  let listener, received = null, sequence = 0;
  bridge.onmessage = event => {
    let message;
    try {
      if (typeof event.data !== 'string' || event.data.length > maxLength) return;
      message = JSON.parse(event.data);
      if (message?.v !== 1) return;
      if (message.type === 'chunk') {
        const {transfer, index, total, data} = message;
        if (!Number.isInteger(total) || !Number.isInteger(index) || total < 1 || total > 256 ||
            index < 0 || index >= total || typeof data !== 'string' || data.length > chunkSize) return;
        if (index === 0) received = {transfer, total, parts:[]};
        if (!received || received.transfer !== transfer || received.total !== total || index !== received.parts.length) {
          received = null; return;
        }
        received.parts.push(data);
        if (index + 1 !== total) return;
        const raw = received.parts.join('');
        received = null;
        message = JSON.parse(raw);
        if (message?.v !== 1 || message.type === 'chunk') return;
      }
    } catch { return }
    listener?.({data:message});
  };
  return {
    addEventListener:(type, fn) => { if (type === 'message') listener = fn },
    postMessage(message) {
      const raw = JSON.stringify({...message, v:1});
      if (raw.length > maxLength) throw Error('音乐地图数据量过大');
      if (raw.length <= chunkSize) { bridge.postMessage(raw); return }
      const parts = [];
      for (let start = 0; start < raw.length;) {
        let end = Math.min(raw.length, start + chunkSize);
        if (end < raw.length && /[\uD800-\uDBFF]/.test(raw[end-1])) end--;
        parts.push(raw.slice(start, end));
        start = end;
      }
      const transfer = String(++sequence);
      if (parts.length > 256) throw Error('音乐地图数据量过大');
      parts.forEach((data, index) => bridge.postMessage(JSON.stringify({
        v:1, type:'chunk', transfer, index, total:parts.length, data,
      })));
    },
  };
})();

let statePending = false;
function flagPending(value) {
  if (value === statePending || !atlasHost) return;
  statePending = value;
  atlasHost.postMessage({type:'pending', value});
}

function confirmReset(commit) {
  const dialog = document.createElement('dialog');
  const label = document.createElement('p');
  label.textContent = '恢复默认会清除本机全部人工分类与主页选择，继续吗？';
  dialog.append(label);
  for (const [text, yes] of [['取消', false], ['恢复默认', true]]) {
    const button = document.createElement('button');
    button.className = 'btn';
    button.textContent = text;
    button.onclick = () => { dialog.close(); if (yes) commit() };
    dialog.append(button);
  }
  dialog.onclose = () => dialog.remove();
  document.body.append(dialog);
  dialog.showModal();
}
