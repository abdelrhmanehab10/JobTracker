const API = "http://127.0.0.1:47391/api/v1/browser/events";

async function getToken() {
  const v = await chrome.storage.local.get(["token"]);
  return v.token || "";
}

function toDomain(url) {
  try {
    return new URL(url).hostname || "";
  } catch {
    return "";
  }
}

async function sendActiveTab(tab) {
  if (!tab || !tab.active) return;

  const token = await getToken();
  if (!token) return;

  const payload = [{
    timestampUtc: new Date().toISOString(),
    browser: "chromium",
    domain: toDomain(tab.url || ""),
    pageTitle: tab.title || "",
    isActive: true,
    url: tab.url || ""
  }];

  try {
    await fetch(API, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "X-WinTrack-Token": token
      },
      body: JSON.stringify(payload)
    });
  } catch {
    // Local collector may be offline.
  }
}

chrome.tabs.onActivated.addListener(async (activeInfo) => {
  const tab = await chrome.tabs.get(activeInfo.tabId);
  await sendActiveTab(tab);
});

chrome.tabs.onUpdated.addListener(async (_tabId, changeInfo, tab) => {
  if (changeInfo.status === "complete" && tab.active) {
    await sendActiveTab(tab);
  }
});
