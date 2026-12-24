const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('winbob', {
  isDesktop: true,
  bootstrap: () => ipcRenderer.invoke('app:bootstrap'),
  saveConfig: (patch) => ipcRenderer.invoke('config:save', patch),
  testPlugin: (payload) => ipcRenderer.invoke('plugin:test', payload),
  clearHistory: () => ipcRenderer.invoke('history:clear'),
  runOcr: (payload) => ipcRenderer.invoke('ocr:run', payload),
  startSnip: () => ipcRenderer.invoke('ocr:snip-start'),
  startTranslate: (payload) => ipcRenderer.invoke('translate:start', payload),
  cancelTranslate: (reqId) => ipcRenderer.send('translate:cancel', reqId),
  onTranslateEvent: (cb) => {
    const handler = (_, data) => cb(data);
    ipcRenderer.on('translate:event', handler);
    return () => ipcRenderer.removeListener('translate:event', handler);
  },
  onQuickAction: (cb) => {
    const handler = (_, data) => cb(data);
    ipcRenderer.on('app:quick-action', handler);
    return () => ipcRenderer.removeListener('app:quick-action', handler);
  },
  windowControl: (action, payload) => ipcRenderer.invoke('window:control', action, payload),
  openExternal: (url) => ipcRenderer.invoke('app:open-external', url)
});
