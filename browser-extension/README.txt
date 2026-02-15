1. Load this folder as an unpacked extension in Chrome/Edge.
2. Open extension storage from DevTools console and set token:
   chrome.storage.local.set({ token: "<value from browser-token.txt>" })
3. Enable browser collector in WinTrack config (`browserCollectorEnabled: true`).
