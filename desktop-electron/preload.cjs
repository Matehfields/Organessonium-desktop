const { contextBridge, ipcRenderer, webUtils } = require('electron');

if (process.isMainFrame) {
  const rendererPlatform = process.platform;
  contextBridge.exposeInMainWorld('organessoniumHost', {
    platform: rendererPlatform,
    post: payload => ipcRenderer.send('organessonium:message', payload),
    subscribe: handler => ipcRenderer.on('organessonium:event', (_event, payload) => handler(payload))
  });

  window.addEventListener('dragover', event => {
    if (event.dataTransfer?.types.includes('Files')) event.preventDefault();
  });
  window.addEventListener('drop', event => {
    if (!event.dataTransfer?.types.includes('Files')) return;
    event.preventDefault();
    if (!event.isTrusted || !document.body?.hasAttribute('data-workspace-file-input')) return;
    const files = Array.from(event.dataTransfer.files, file => webUtils.getPathForFile(file)).filter(Boolean);
    if (files.length) ipcRenderer.send('organessonium:drop', files);
  });
}
