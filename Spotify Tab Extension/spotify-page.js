(() => {
if (globalThis.myDockSpotifyPageLoaded) return;
globalThis.myDockSpotifyPageLoaded = true;

function trackPath(link) {
  try {
    const url = new URL(link, location.href);
    if (url.origin !== "https://open.spotify.com") return "";
    return url.pathname.replace(/^\/intl-[\w-]+(?=\/track\/)/, "").replace(/\/$/, "");
  } catch {
    return "";
  }
}

function playControl(container) {
  const controls = Array.from(container.querySelectorAll('button[data-testid="play-button"], button[aria-label]'))
    .filter(button => !button.disabled && /^play(?:\s|$)/i.test(button.getAttribute("aria-label") || ""));
  return controls.length === 1 ? controls[0] : null;
}

function normalized(value) {
  return String(value || "").normalize("NFKC").trim().replace(/\s+/g, " ").toLocaleLowerCase();
}

function artistMatches(value, expected) {
  const actual = normalized(value);
  const artist = normalized(expected);
  return !!artist && (actual === artist ||
    actual.split(/\s*,\s*/)[0] === artist.split(/\s*,\s*/)[0]);
}

function matchesTrack(link, container, title, artist) {
  const artists = Array.from(container.querySelectorAll('a[href*="/artist/"]'), item => item.textContent.trim());
  return normalized(link.textContent) === normalized(title) && artistMatches(artists.join(", "), artist);
}

function currentPlayingTrack() {
  const player = document.querySelector('[data-testid="now-playing-widget"]');
  const metadata = navigator.mediaSession?.metadata;
  const playing = playbackState(transportControl("resume"));

  const link = player?.querySelector('a[href*="/track/"]');
  const artists = Array.from(player?.querySelectorAll('a[href*="/artist/"]') ?? [], item => item.textContent.trim())
    .filter(Boolean);
  const title = link?.textContent?.trim() || metadata?.title?.trim();
  if (!title) return null;
  const artist = artists.join(", ") || (normalized(metadata?.title) === normalized(title) ? metadata?.artist?.trim() : "");
  if (!artist) return null;
  const path = link ? trackPath(link.href) : "";
  const readTime = testId => {
    const value = document.querySelector('[data-testid="' + testId + '"]')?.textContent.trim();
    return /^\d+(?::\d{2}){1,2}$/.test(value ?? "")
      ? value.split(":").reduce((seconds, part) => seconds * 60 + Number(part), 0) : 0;
  };
  return {
    title, artist, url: path ? location.origin + path : "", playing,
    position: readTime("playback-position"), duration: readTime("playback-duration"),
    canPrevious: !!transportControl("previous"), canNext: !!transportControl("next"), canSeek: !!progressInput()
  };
}

function transportControl(action) {
  const suffix = action === "previous" ? "skip-back" : action === "next" ? "skip-forward" : "playpause";
  const button = document.querySelector('[data-testid="control-button-' + suffix + '"]');
  return button && !button.disabled && button.getAttribute("aria-disabled") !== "true" ? button : null;
}

function playbackState(button) {
  const label = button?.getAttribute("aria-label") || button?.getAttribute("title") || "";
  if (/^pause\b/i.test(label)) return true;
  if (/^play\b/i.test(label)) return false;
  if (button?.querySelector('[data-testid="pause-icon"]')) return true;
  if (button?.querySelector('[data-testid="play-icon"]')) return false;
  const state = navigator.mediaSession?.playbackState;
  return state === "playing" ? true : state === "paused" ? false : null;
}

function progressInput() {
  const input = document.querySelector(
    '[data-testid="playback-progressbar"] input[type="range"], input[type="range"][data-testid="playback-progressbar"], ' +
    '[data-testid="playback-progressbar"] input, input[type="range"][aria-label="Change progress"]'
  );
  return input && !input.disabled && input.getAttribute("aria-disabled") !== "true"
    && Number(input.max) > Number(input.min) ? input : null;
}

function matchesSeekTrack(track, command) {
  return track && normalized(track.title) === normalized(command.title)
    && normalized(track.artist) === normalized(command.artist)
    && !(command.url && track.url && trackPath(command.url) !== trackPath(track.url));
}

async function seekPlayback(command) {
  const track = currentPlayingTrack();
  if (!matchesSeekTrack(track, command) || !Number.isFinite(command.position) || track.duration <= 0) return {};
  const input = progressInput();
  if (!input) return {};
  const ratio = Math.min(1, Math.max(0, command.position / track.duration));
  const minimum = Number(input.min);
  const value = minimum + ratio * (Number(input.max) - minimum);
  const bounds = input.getBoundingClientRect();
  const point = { bubbles: true, button: 0, clientX: bounds.left + bounds.width * ratio,
    clientY: bounds.top + bounds.height / 2 };
  input.dispatchEvent(new PointerEvent("pointerdown", { ...point, pointerId: 1, pointerType: "mouse", buttons: 1 }));
  input.dispatchEvent(new MouseEvent("mousedown", { ...point, buttons: 1 }));
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(input, String(value));
  input.dispatchEvent(new Event("input", { bubbles: true }));
  input.dispatchEvent(new Event("change", { bubbles: true }));
  input.dispatchEvent(new PointerEvent("pointerup", { ...point, pointerId: 1, pointerType: "mouse" }));
  input.dispatchEvent(new MouseEvent("mouseup", point));
  const target = ratio * track.duration;
  for (let attempt = 0; attempt < 8; attempt++) {
    await new Promise(resolve => setTimeout(resolve, 150));
    const current = currentPlayingTrack();
    if (!matchesSeekTrack(current, command)) break;
    if (Math.abs(current.position - target) <= 2) return { controlled: true };
  }
  return {};
}

function controlPlayback(command) {
  if (!["resume", "pause", "previous", "next"].includes(command.action)) return {};
  const button = transportControl(command.action);
  if (!button) return {};
  if (command.action === "previous" || command.action === "next")
    return { controlled: !!clickPlay(button, command.id).clicked };
  const playing = playbackState(button);
  const desired = command.action === "resume";
  if (playing === desired) return { controlled: true };
  if (playing !== null) clickPlay(button, command.id);
  return {};
}

let lastClick = "";

function clickPlay(button, id) {
  if (!button || button.disabled) return {};
  if (lastClick !== id) {
    lastClick = id;
    button.click();
  }
  return { clicked: true };
}

function playSavedTrack(command) {
  const { url, title, artist, id, observe } = command;
  const target = url ? trackPath(url) : "";
  if (url && !/^\/track\/[A-Za-z0-9]+$/.test(target)) return {};
  const nowPlaying = document.querySelector('[data-testid="now-playing-widget"]');
  const transport = document.querySelector('[data-testid="control-button-playpause"]');
  const metadata = navigator.mediaSession?.metadata;
  const metadataMatches = normalized(title) === normalized(metadata?.title) &&
    artistMatches(metadata?.artist, artist);
  const liveLinks = nowPlaying ? Array.from(nowPlaying.querySelectorAll('a[href*="/track/"]')) : [];
  const isCurrent = liveLinks.some(link => matchesTrack(link, nowPlaying, title, artist)
    || (!artist && target && trackPath(link.href) === target && normalized(link.textContent) === normalized(title)));
  if (isCurrent || metadataMatches) {
    const playing = playbackState(transport);
    if (playing === true) return { playing: true };
    if (playing === false) return observe ? {} : clickPlay(transport, id);
  }
  if (observe || lastClick === id) return {};

  for (const link of document.querySelectorAll('main a[href*="/track/"]')) {
    const row = link.closest('[data-testid="tracklist-row"], [role="row"]');
    if (!row || !(matchesTrack(link, row, title, artist)
        || (!artist && target && trackPath(link.href) === target && normalized(link.textContent) === normalized(title)))) continue;
    const play = playControl(row);
    if (play) return clickPlay(play, id);
  }
  if (!target || trackPath(location.href) !== target) return {};
  const main = document.querySelector("main");
  if (!main) return {};
  const heading = main.querySelector("h1");
  if (normalized(heading?.textContent) !== normalized(title)) return {};
  if (artist) return {};
  const header = Array.from(main.querySelectorAll('button[data-testid="play-button"]')).find(button =>
    /^play(?:\s|$)/i.test(button.getAttribute("aria-label") || "") &&
    !button.closest('[data-testid="tracklist-row"], [role="row"]'));
  return clickPlay(header, id);
}

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id) return;
  if (message?.type === "play-saved-spotify-track") respond(playSavedTrack(message));
  if (message?.type === "mydock-spotify-control") {
    if (message.action === "seek") {
      seekPlayback(message).then(respond, () => respond({}));
      return true;
    }
    respond(controlPlayback(message));
  }
  if (message?.type === "mydock-spotify-seek-check") {
    const track = currentPlayingTrack();
    respond(matchesSeekTrack(track, message) ? track : {});
  }
  if (message?.type === "mydock-spotify-now-playing") respond(currentPlayingTrack() ?? {});
});
chrome.runtime.sendMessage({ type: "spotify-tab-ready" }).catch(() => {});
})();
