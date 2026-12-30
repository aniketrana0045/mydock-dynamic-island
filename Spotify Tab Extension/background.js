const bridgeUrl = "http://127.0.0.1:43838";
const reconnectAlarm = "mydock-spotify-reconnect";
const spotifyTabs = () => chrome.tabs.query({ url: "https://open.spotify.com/*" });
const delay = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));
let polling = false;
let bridgeToken = "";

async function browserName() {
  const brands = navigator.userAgentData?.brands?.map(item => item.brand) ?? [];
  if (brands.some(brand => brand.includes("Edge"))) return "msedge";
  if (brands.some(brand => brand.includes("Brave"))) return "brave";
  try {
    if (await navigator.brave?.isBrave?.()) return "brave";
  } catch {}
  return "chrome";
}

async function request(path, method = "GET", playing = null) {
  if (!bridgeToken) {
    const response = await fetch(chrome.runtime.getURL("bridge-config.json"), { cache: "no-store" });
    bridgeToken = (await response.json()).token;
  }
  const headers = { Authorization: "Bearer " + bridgeToken, "X-MyDock-Controls": "2" };
  if (playing !== null) headers["X-MyDock-Playing"] = playing;
  const response = await fetch(bridgeUrl + path, {
    method,
    headers,
    cache: "no-store",
    signal: AbortSignal.timeout(2500)
  });
  if (response.status === 401) bridgeToken = "";
  return response;
}

async function tellTab(tabId, message) {
  try {
    return await chrome.tabs.sendMessage(tabId, message);
  } catch {
    return null;
  }
}

async function playingTrack(tabs) {
  const audible = tabs.filter(tab => tab.audible);
  const tab = pickTab(tabs, audible);
  if (!tab) return "-";
  const message = { type: "mydock-spotify-now-playing" };
  try {
    let track = await tellTab(tab.id, message);
    if (track === null && tab.status === "complete") {
      await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["spotify-page.js"] });
      track = await tellTab(tab.id, message);
    }
    if (!track?.title || !track?.artist) return "-";
    const value = encodeURIComponent(JSON.stringify({
      ...track, playing: typeof track.playing === "boolean" ? track.playing : Boolean(tab.audible)
    }));
    return value.length <= 4096 ? value : "-";
  } catch {
    return null;
  }
}

function pickTab(tabs, audible = tabs.filter(tab => tab.audible)) {
  const candidates = audible.length ? audible : tabs;
  return candidates.slice().sort((left, right) => (right.lastAccessed ?? 0) - (left.lastAccessed ?? 0))[0];
}

async function commandTab(tabs, open, destination = "https://open.spotify.com/") {
  if (tabs.length || !open) return pickTab(tabs);
  // A tab may have opened between the polling request and receipt of the command.
  const existing = await spotifyTabs();
  return pickTab(existing) ?? await chrome.tabs.create({ url: destination, active: false });
}

async function seekInSpotify(command, tabs) {
  // Require the Spotify tab's own metadata before using either of its playback controls.
  const match = tab => tellTab(tab.id, { ...command, type: "mydock-spotify-seek-check" });
  const preferred = pickTab(tabs);
  if (!preferred) return "tab";
  const candidates = [preferred, ...tabs.filter(tab => tab.id !== preferred.id)];
  for (const tab of candidates) {
    let track = await match(tab);
    if (track === null && tab.status === "complete") {
      try {
        await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["spotify-page.js"] });
        track = await match(tab);
      } catch {}
    }
    if (!track?.title || !track?.artist) continue;
    try {
      const [result] = await chrome.scripting.executeScript({
        target: { tabId: tab.id }, world: "MAIN",
        func: (position, title, artist) => location.origin === "https://open.spotify.com"
          && window.myDockSpotifySeek?.(position, title, artist),
        args: [command.position, track.title, track.artist]
      });
      if (result?.result) {
        for (let attempt = 0; attempt < 6; attempt++) {
          await delay(150);
          const current = await match(tab);
          if (!current?.title) break;
          if (Math.abs(current.position - command.position) <= 2) return "controlled";
        }
      }
    } catch {}
    const result = await tellTab(tab.id, { ...command, type: "mydock-spotify-control" });
    return result?.controlled ? "controlled" : "unavailable";
  }
  return "unavailable";
}

async function control(command, tabs) {
  if (command.action === "seek") return seekInSpotify(command, tabs);
  if (!["resume", "pause", "previous", "next"].includes(command.action)) return "unavailable";
  const tab = await commandTab(tabs, command.action === "resume");
  if (!tab) return "tab";
  const message = { ...command, type: "mydock-spotify-control" };
  const attempts = command.action === "resume" ? 35 : command.action === "pause" ? 5 : 1;
  for (let attempt = 0; attempt < attempts; attempt++) {
    const result = await tellTab(tab.id, message);
    if (result?.controlled) return "controlled";
    if (attempt === 0 && result === null) {
      const current = await chrome.tabs.get(tab.id);
      if (current.status === "complete" && current.url?.startsWith("https://open.spotify.com/")) {
        await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["spotify-page.js"] });
        if ((await tellTab(tab.id, message))?.controlled) return "controlled";
      }
    }
    if (attempt + 1 < attempts) await delay(450);
  }
  return "unavailable";
}

async function play(command, tabs) {
  const target = command.url ? new URL(command.url) : null;
  if (target && (target.origin !== "https://open.spotify.com" ||
      !/^\/track\/[A-Za-z0-9]+$/.test(target.pathname))) return "unavailable";
  if (!target && (!command.title || !command.artist)) return "unavailable";

  const lookup = command.title && command.artist
    ? new URL("/search/" + encodeURIComponent(command.title + " " + command.artist), "https://open.spotify.com")
    : target;
  const tab = await commandTab(tabs, true, lookup.href);
  if (!tab) return "tab";

  const message = { ...command, type: "play-saved-spotify-track" };
  let immediate = await tellTab(tab.id, message);
  if (!immediate && tab.status === "complete") {
    try {
      await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["spotify-page.js"] });
      immediate = await tellTab(tab.id, message);
    } catch {}
  }
  if (immediate?.playing) return "playing";

  if (!immediate?.clicked) {
    const current = await chrome.tabs.get(tab.id);
    const address = new URL(current.pendingUrl ?? current.url ?? tab.pendingUrl ?? tab.url ?? lookup.href);
    if (address.origin !== lookup.origin) return "tab";
    const path = value => decodeURIComponent(value.pathname).replace(/^\/intl-[\w-]+(?=\/)/, "").replace(/\/$/, "");
    if (path(address) !== path(lookup)) await chrome.tabs.update(tab.id, { url: lookup.href });
  }
  for (let attempt = 0; attempt < 30; attempt++) {
    await delay(450);
    const result = await tellTab(tab.id, { ...message, observe: Boolean(immediate?.clicked) });
    if (result?.playing) return "played";
    if (result?.clicked) immediate = result;
  }
  return "unavailable";
}

async function poll() {
  if (polling) return;
  polling = true;
  try {
    const browser = await browserName();
    for (;;) {
      await delay(700);
      try {
        const tabs = await spotifyTabs();
        const response = await request("/next/" + browser + "/" + (tabs.length ? "open" : "closed-v2"),
          "GET", await playingTrack(tabs));
        if (response.status !== 200) continue;
        const command = await response.json();
        if (!/^[0-9a-f]{32}$/.test(command.id)) continue;
        let result = "unavailable";
        try { result = await (command.action ? control(command, tabs) : play(command, tabs)); } catch {}
        await request("/result/" + command.id + "/" + result, "POST");
      } catch {
        await delay(1200);
      }
    }
  } finally {
    polling = false;
  }
}

chrome.runtime.onMessage.addListener(message => {
  if (message?.type === "spotify-tab-ready") void poll();
});
chrome.runtime.onStartup.addListener(() => void poll());
chrome.runtime.onInstalled.addListener(() => void poll());
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === reconnectAlarm) void poll();
});
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.url?.startsWith("https://open.spotify.com/")) void poll();
});
chrome.alarms.get(reconnectAlarm).then(alarm => {
  if (!alarm) return chrome.alarms.create(reconnectAlarm, { periodInMinutes: .5 });
}).catch(() => {});
void poll();
