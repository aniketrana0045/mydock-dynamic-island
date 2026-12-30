(() => {
  const session = navigator.mediaSession;
  if (!session || typeof session.setActionHandler !== "function" || window.myDockSpotifySeek) return;
  const setActionHandler = session.setActionHandler;
  let seekTo = null;

  // Keep Spotify's registered seek action available to the extension in the page's own world.
  session.setActionHandler = function (action, handler) {
    const result = setActionHandler.call(this, action, handler);
    if (this === session && action === "seekto") seekTo = handler;
    return result;
  };

  window.myDockSpotifySeek = (seconds, title, artist) => {
    const normalize = value => String(value || "").normalize("NFKC").trim().toLowerCase();
    const media = session.metadata;
    if (!seekTo || !Number.isFinite(seconds) || seconds < 0 || !title || !artist ||
        normalize(media?.title) !== normalize(title) || normalize(media?.artist) !== normalize(artist)) return false;
    seekTo({ action: "seekto", seekTime: seconds, fastSeek: false });
    return true;
  };
})();
