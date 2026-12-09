const NATIVE_HOST_NAME = "com.youtubefix.goodline";
const KEEP_ALIVE_ALARM = "ytfix_keepalive";

const DEFAULT_DOMAINS = [
  "youtube.com",
  "www.youtube.com",
  "m.youtube.com",
  "music.youtube.com",
  "youtu.be",
  "yt.be",
  "googlevideo.com",
  "ytimg.com",
  "i.ytimg.com",
  "s.ytimg.com",
  "yt3.ggpht.com",
  "yt4.ggpht.com",
  "ggpht.com",
  "youtubei.googleapis.com",
  "youtube.googleapis.com",
  "jnn-pa.googleapis.com",
  "youtube-nocookie.com",
  "youtubekids.com",
  "gstatic.com",
  "www.gstatic.com",
  "fonts.gstatic.com",
  "googleusercontent.com",
  "redirector.googlevideo.com",
  "manifest.googlevideo.com",
  "discord.com",
  "ptb.discord.com",
  "canary.discord.com",
  "discordapp.com",
  "discordapp.net",
  "discord.gg",
  "discord.media",
  "cdn.discordapp.com",
  "media.discordapp.net",
  "gateway.discord.gg",
  "telegram.org",
  "web.telegram.org",
  "t.me",
  "telegram.me",
  "telegra.ph",
  "telesco.pe",
  "api.telegram.org"
];

let nativePort = null;
let reqSeq = 1;
const pendingRequests = new Map();
let isStopping = false;
let startInFlight = null;
let lastAutoStartAt = 0;

const TG_FALLBACK_DOMAINS = new Set([
  "telegram.org",
  "web.telegram.org",
  "t.me",
  "telegram.me",
  "telegra.ph",
  "telesco.pe",
  "api.telegram.org"
]);

function buildPacScript(proxyPort, domains, customDomains = [], enableTelegram = true) {
  const merged = new Set();
  const baseList = domains && domains.length
    ? domains
    : (enableTelegram ? DEFAULT_DOMAINS : DEFAULT_DOMAINS.filter((d) => !TG_FALLBACK_DOMAINS.has(d)));
  for (const d of baseList) {
    const clean = String(d).trim().toLowerCase();
    if (clean) merged.add(clean);
  }
  for (const d of (customDomains || [])) {
    const clean = String(d).trim().toLowerCase();
    if (clean) merged.add(clean);
  }
  const checks = Array.from(merged).map((d) => `dnsDomainIs(h, ".${d}") || h === "${d}"`).join(" || ");
  return `function FindProxyForURL(url, host) {
  var h = host.toLowerCase();
  if (${checks}) {
    return "PROXY 127.0.0.1:${proxyPort}";
  }
  return "DIRECT";
}`;
}

async function applyChromePac(proxyPort, domains, customDomains = [], enableTelegram = true) {
  const pacData = buildPacScript(proxyPort, domains, customDomains, enableTelegram);
  await chrome.proxy.settings.set({
    value: {
      mode: "pac_script",
      pacScript: { data: pacData }
    },
    scope: "regular"
  });
}

async function clearChromePac() {
  await chrome.proxy.settings.clear({ scope: "regular" });
}

const STATE_DEFAULTS = {
  enabled: false,
  busy: false,
  busyText: "",
  proxyPort: null,
  strategyId: null,
  strategyTitle: null,
  avgMs: null,
  tgTunnelId: null,
  tgTunnelTitle: null,
  tgAvgMs: null,
  ispName: null,
  ispDomain: null,
  ispIcon: null,
  lang: "ru",
  enableTelegramTunnel: true,
  dnsMode: "auto",
  tgMode: "auto",
  telegramProxy: "",
  customRoute: "auto",
  customDomains: [],
  githubRepo: "",
  githubBranch: "main",
  autoCheckUpdates: true,
  localVersion: "1.5.0",
  remoteVersion: null,
  updateAvailable: false,
  updateStatus: "",
  lastUpdateCheck: 0,
  probes: [],
  customProbes: [],
  error: null
};

async function getFullState() {
  return await chrome.storage.local.get(STATE_DEFAULTS);
}

async function getConfigPayload() {
  const st = await chrome.storage.local.get({
    enableTelegramTunnel: true,
    dnsMode: "auto",
    tgMode: "auto",
    telegramProxy: "",
    customRoute: "auto",
    customDomains: [],
    githubRepo: "",
    githubBranch: "main"
  });
  return {
    enableTelegramTunnel: st.enableTelegramTunnel !== false,
    dnsMode: st.dnsMode || "auto",
    tgMode: st.tgMode || "auto",
    telegramProxy: st.telegramProxy || "",
    customRoute: st.customRoute || "auto",
    customDomains: Array.isArray(st.customDomains) ? st.customDomains : [],
    githubRepo: st.githubRepo || "",
    githubBranch: st.githubBranch || "main"
  };
}

async function setState(patch) {
  const prev = await getFullState();
  const next = { ...prev, ...patch };
  await chrome.storage.local.set(next);
  await updateBadge(next);
  return next;
}

async function updateBadge(state) {
  if (state.busy) {
    await chrome.action.setBadgeText({ text: "..." });
    await chrome.action.setBadgeBackgroundColor({ color: "#f59e0b" });
  } else if (state.error) {
    await chrome.action.setBadgeText({ text: "ERR" });
    await chrome.action.setBadgeBackgroundColor({ color: "#ef4444" });
  } else if (state.enabled) {
    await chrome.action.setBadgeText({ text: "ON" });
    await chrome.action.setBadgeBackgroundColor({ color: "#22c55e" });
  } else {
    await chrome.action.setBadgeText({ text: "" });
  }
}

function rejectAllPending(reason) {
  for (const [, entry] of pendingRequests) {
    clearTimeout(entry.timer);
    entry.reject(new Error(reason));
  }
  pendingRequests.clear();
}

function ensureNativePort() {
  if (nativePort) {
    return nativePort;
  }
  const port = chrome.runtime.connectNative(NATIVE_HOST_NAME);
  port.onMessage.addListener((msg) => {
    if (msg && msg.reqId && pendingRequests.has(msg.reqId)) {
      const entry = pendingRequests.get(msg.reqId);
      pendingRequests.delete(msg.reqId);
      clearTimeout(entry.timer);
      entry.resolve(msg);
    }
  });
  port.onDisconnect.addListener(async () => {
    nativePort = null;
    rejectAllPending("Native host disconnected");
    if (isStopping) {
      return;
    }
    const st = await chrome.storage.local.get({ enabled: false });
    if (st.enabled) {
      // Preserve enabled=true across browser shutdown/restart so next startup auto-connects.
      // If browser stays open and native_host exited unexpectedly, auto-reconnect once.
      setTimeout(async () => {
        try {
          const cur = await chrome.storage.local.get({ enabled: false });
          if (cur.enabled && !isStopping && !startInFlight && Date.now() - lastAutoStartAt > 5000) {
            lastAutoStartAt = Date.now();
            await startBypass(false, true);
          }
        } catch (_) {}
      }, 650);
    }
  });
  nativePort = port;
  return port;
}

function sendNative(action, extra = {}, timeoutMs = 45000) {
  return new Promise((resolve, reject) => {
    let port;
    try {
      port = ensureNativePort();
    } catch (err) {
      reject(err);
      return;
    }
    const reqId = reqSeq++;
    const timer = setTimeout(() => {
      pendingRequests.delete(reqId);
      reject(new Error("Таймаут ответа от локального модуля"));
    }, timeoutMs);
    pendingRequests.set(reqId, { resolve, reject, timer });
    try {
      port.postMessage({ reqId, action, ...extra });
    } catch (err) {
      pendingRequests.delete(reqId);
      clearTimeout(timer);
      reject(err);
    }
  });
}

async function runStartBypass(forceRetune = false, autoRestore = false) {
  const cur = await getFullState();
  const cfg = await getConfigPayload();
  const busyMsg = forceRetune
    ? (cur.lang === "en" ? "Finding fastest working strategy..." : "Поиск рабочей стратегии с минимальным пингом...")
    : (cur.lang === "en" ? "Connecting (saved strategy)..." : "Подключение (сохранённая стратегия)...");
  await setState({
    busy: true,
    busyText: busyMsg,
    error: null
  });

  try {
    const resp = await sendNative(forceRetune ? "retune" : "start", cfg, 90000);
    if (!resp || !resp.ok || !resp.proxyPort) {
      throw new Error((resp && resp.error) || (cur.lang === "en" ? "Failed to start bypass" : "Не удалось запустить обход"));
    }
    const mergedCustom = Array.isArray(resp.customDomains) && resp.customDomains.length ? resp.customDomains : cfg.customDomains;
    await applyChromePac(resp.proxyPort, resp.domains, mergedCustom, cfg.enableTelegramTunnel !== false);
    await chrome.alarms.create(KEEP_ALIVE_ALARM, { periodInMinutes: 0.33 });
    return await setState({
      enabled: true,
      busy: false,
      busyText: "",
      proxyPort: resp.proxyPort,
      strategyId: resp.strategyId || null,
      strategyTitle: resp.strategyTitle || null,
      avgMs: resp.avgMs || null,
      tgTunnelId: resp.tgTunnelId || null,
      tgTunnelTitle: resp.tgTunnelTitle || null,
      tgAvgMs: resp.tgAvgMs || null,
      ispName: resp.ispName || cur.ispName || null,
      ispDomain: resp.ispDomain || cur.ispDomain || null,
      ispIcon: resp.ispIcon || cur.ispIcon || null,
      localVersion: resp.localVersion || cur.localVersion || "1.5.0",
      githubRepo: cur.githubRepo || resp.githubRepo || "",
      customDomains: mergedCustom,
      probes: resp.probes || [],
      customProbes: resp.customProbes || [],
      error: null
    });
  } catch (err) {
    if (nativePort) {
      try {
        nativePort.disconnect();
      } catch (_) {}
      nativePort = null;
    }
    if (autoRestore) {
      await chrome.alarms.create(KEEP_ALIVE_ALARM, { periodInMinutes: 0.33 });
      return await setState({
        enabled: true,
        busy: false,
        busyText: "",
        error: String(err.message || err)
      });
    }
    await clearChromePac();
    return await setState({
      enabled: false,
      busy: false,
      busyText: "",
      proxyPort: null,
      error: String(err.message || err)
    });
  }
}

async function startBypass(forceRetune = false, autoRestore = false) {
  if (startInFlight) {
    if (!forceRetune) {
      return await startInFlight;
    }
    await startInFlight.catch(() => {});
  }
  const p = runStartBypass(forceRetune, autoRestore).finally(() => {
    if (startInFlight === p) startInFlight = null;
  });
  startInFlight = p;
  return await p;
}

async function stopBypass() {
  isStopping = true;
  try {
    await chrome.alarms.clear(KEEP_ALIVE_ALARM);
    await clearChromePac();
    try {
      if (nativePort) {
        await sendNative("stop", {}, 4000).catch(() => {});
        nativePort.disconnect();
        nativePort = null;
      }
    } catch (_) {
      nativePort = null;
    }
    return await setState({
      enabled: false,
      busy: false,
      busyText: "",
      proxyPort: null,
      avgMs: null,
      tgTunnelTitle: null,
      tgAvgMs: null,
      customProbes: [],
      error: null
    });
  } finally {
    isStopping = false;
  }
}

async function checkNodes(actionName = "check") {
  const st = await getFullState();
  const cfg = await getConfigPayload();
  if (!st.enabled) {
    return st;
  }
  await setState({ busy: true, busyText: st.lang === "en" ? "Checking nodes and domains..." : "Проверка узлов и адресов...", error: null });
  try {
    const resp = await sendNative(actionName, cfg, 45000);
    if (!resp || !resp.ok || !resp.running) {
      return await startBypass(false);
    }
    await applyChromePac(resp.proxyPort || st.proxyPort, resp.domains, cfg.customDomains, cfg.enableTelegramTunnel !== false);
    return await setState({
      busy: false,
      busyText: "",
      probes: resp.probes || [],
      customProbes: resp.customProbes || [],
      strategyTitle: resp.strategyTitle || st.strategyTitle,
      tgTunnelId: resp.tgTunnelId !== undefined ? resp.tgTunnelId : st.tgTunnelId,
      tgTunnelTitle: resp.tgTunnelTitle !== undefined ? resp.tgTunnelTitle : st.tgTunnelTitle,
      tgAvgMs: resp.tgAvgMs !== undefined ? resp.tgAvgMs : st.tgAvgMs,
      ispName: resp.ispName || st.ispName || null,
      ispDomain: resp.ispDomain || st.ispDomain || null,
      ispIcon: resp.ispIcon || st.ispIcon || null,
      error: null
    });
  } catch (err) {
    return await setState({ busy: false, busyText: "", error: String(err.message || err) });
  }
}

async function applySettings(msg) {
  await setState({
    enableTelegramTunnel: msg.enableTelegramTunnel !== false,
    dnsMode: msg.dnsMode || "auto",
    tgMode: msg.tgMode || "auto",
    telegramProxy: String(msg.telegramProxy || "").trim(),
    customRoute: msg.customRoute || "auto",
    customDomains: Array.isArray(msg.customDomains) ? msg.customDomains : [],
    githubRepo: typeof msg.githubRepo === "string" ? msg.githubRepo.trim() : "",
    githubBranch: typeof msg.githubBranch === "string" && msg.githubBranch.trim() ? msg.githubBranch.trim() : "main",
    autoCheckUpdates: msg.autoCheckUpdates !== false
  });

  const st = await getFullState();
  const cfg = await getConfigPayload();
  if (!st.enabled) {
    // Persist custom_domains.txt and version.json even while bypass is off
    try {
      const resp = await sendNative("apply_settings", cfg, 8000);
      if (nativePort) {
        nativePort.disconnect();
        nativePort = null;
      }
      if (resp && Array.isArray(resp.customDomains)) {
        return await setState({ customDomains: resp.customDomains });
      }
    } catch (_) {}
    return await getFullState();
  }
  return await checkNodes("apply_settings");
}

async function checkGithubUpdate(repoOverride, branchOverride, silent = false) {
  const st = await getFullState();
  const repo = typeof repoOverride === "string" ? repoOverride.trim() : (st.githubRepo || "");
  const branch = typeof branchOverride === "string" && branchOverride.trim() ? branchOverride.trim() : (st.githubBranch || "main");
  if (!silent) {
    await setState({ busy: true, busyText: st.lang === "en" ? "Checking GitHub updates..." : "Проверка обновлений на GitHub...", error: null });
  }
  try {
    const resp = await sendNative("check_update", { githubRepo: repo, githubBranch: branch }, 15000);
    if (!st.enabled && nativePort) {
      nativePort.disconnect();
      nativePort = null;
    }
    if (!resp || !resp.ok) {
      throw new Error((resp && resp.error) || (st.lang === "en" ? "GitHub update check failed" : "Не удалось проверить обновления с GitHub"));
    }
    let statusKey = "upToDate";
    if (!resp.hasRepo) statusKey = "noRepo";
    else if (resp.updateAvailable) statusKey = "avail";
    return await setState({
      busy: false,
      busyText: "",
      githubRepo: resp.repo !== undefined ? resp.repo : repo,
      githubBranch: resp.branch || branch,
      localVersion: resp.localVersion || st.localVersion,
      remoteVersion: resp.remoteVersion || null,
      updateAvailable: Boolean(resp.updateAvailable),
      updateStatus: statusKey,
      lastUpdateCheck: Date.now(),
      error: silent ? st.error : null
    });
  } catch (err) {
    if (!st.enabled && nativePort) {
      nativePort.disconnect();
      nativePort = null;
    }
    if (silent) return st;
    return await setState({
      busy: false,
      busyText: "",
      updateStatus: "err",
      error: String(err.message || err)
    });
  }
}

async function applyGithubUpdate(repoOverride, branchOverride) {
  const st = await getFullState();
  const repo = typeof repoOverride === "string" ? repoOverride.trim() : (st.githubRepo || "");
  const branch = typeof branchOverride === "string" && branchOverride.trim() ? branchOverride.trim() : (st.githubBranch || "main");
  await setState({ busy: true, busyText: st.lang === "en" ? "Downloading update from GitHub..." : "Скачивание обновления с GitHub...", error: null });
  try {
    const resp = await sendNative("apply_update", { githubRepo: repo, githubBranch: branch }, 45000);
    if (!resp || !resp.ok || !resp.updated) {
      throw new Error((resp && resp.error) || (st.lang === "en" ? "GitHub update failed" : "Не удалось установить обновление с GitHub"));
    }
    const next = await setState({
      busy: false,
      busyText: "",
      githubRepo: resp.repo || repo,
      githubBranch: resp.branch || branch,
      localVersion: resp.localVersion || st.localVersion,
      remoteVersion: resp.remoteVersion || resp.localVersion || st.localVersion,
      updateAvailable: false,
      updateStatus: "updated",
      lastUpdateCheck: Date.now(),
      error: null
    });
    if (resp.reloadRequired) {
      if (nativePort) {
        try { nativePort.disconnect(); } catch (_) {}
        nativePort = null;
      }
      setTimeout(() => {
        try { chrome.runtime.reload(); } catch (_) {}
      }, 300);
    }
    return next;
  } catch (err) {
    return await setState({
      busy: false,
      busyText: "",
      updateStatus: "err",
      error: String(err.message || err)
    });
  }
}

async function restoreConnectionIfEnabled() {
  if (isStopping || startInFlight) return;
  const st = await getFullState();
  if (st.autoCheckUpdates !== false && (!st.lastUpdateCheck || Date.now() - st.lastUpdateCheck > 6 * 3600 * 1000)) {
    setTimeout(() => { checkGithubUpdate(undefined, undefined, true).catch(() => {}); }, 4000);
  }
  if (!st.enabled) {
    await clearChromePac();
    await updateBadge(st);
    return;
  }
  await chrome.alarms.create(KEEP_ALIVE_ALARM, { periodInMinutes: 0.33 });
  try {
    if (nativePort) {
      const resp = await sendNative("ping", {}, 3000);
      if (resp && resp.running) {
        const patch = {};
        if (resp.localVersion) patch.localVersion = resp.localVersion;
        if (!st.githubRepo && resp.githubRepo) patch.githubRepo = resp.githubRepo;
        if (Object.keys(patch).length > 0) await setState(patch);
        await updateBadge({ ...st, ...patch, busy: false, error: null });
        return;
      }
    }
  } catch (_) {}
  lastAutoStartAt = Date.now();
  await startBypass(false, true);
}

chrome.alarms.onAlarm.addListener(async (alarm) => {
  if (alarm.name !== KEEP_ALIVE_ALARM) return;
  if (isStopping || startInFlight) return;
  const st = await chrome.storage.local.get({ enabled: false });
  if (!st.enabled) return;
  try {
    const resp = await sendNative("ping", {}, 4000);
    if (!resp || !resp.running) {
      await startBypass(false, true);
    }
  } catch (_) {
    await startBypass(false, true);
  }
});

chrome.runtime.onStartup.addListener(async () => {
  await restoreConnectionIfEnabled();
});

chrome.runtime.onInstalled.addListener(async (details) => {
  const prev = await chrome.storage.local.get({ enabled: false, telegramProxy: "" });
  const patch = { busy: false, busyText: "", error: null };
  if (details && details.reason === "install") {
    await clearChromePac();
    patch.enabled = false;
  }
  if (details && details.reason === "update" && prev.telegramProxy === "127.0.0.1:9050") {
    patch.telegramProxy = "";
  }
  await setState(patch);
  if (prev.enabled && (!details || details.reason !== "install")) {
    await restoreConnectionIfEnabled();
  }
});

// Restore connection on cold service worker boot as well (handles quick browser restarts)
setTimeout(() => {
  restoreConnectionIfEnabled().catch(() => {});
}, 150);

chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  (async () => {
    if (!msg || !msg.cmd) {
      sendResponse({ error: "No command" });
      return;
    }
    if (msg.cmd === "get_state") {
      sendResponse(await getFullState());
    } else if (msg.cmd === "set_lang") {
      sendResponse(await setState({ lang: msg.lang === "en" ? "en" : "ru" }));
    } else if (msg.cmd === "apply_settings") {
      sendResponse(await applySettings(msg));
    } else if (msg.cmd === "toggle") {
      const st = await chrome.storage.local.get({ enabled: false });
      sendResponse(st.enabled ? await stopBypass() : await startBypass(false));
    } else if (msg.cmd === "retune") {
      sendResponse(await startBypass(true));
    } else if (msg.cmd === "check") {
      sendResponse(await checkNodes());
    } else if (msg.cmd === "check_update") {
      sendResponse(await checkGithubUpdate(msg.githubRepo, msg.githubBranch, false));
    } else if (msg.cmd === "apply_update") {
      sendResponse(await applyGithubUpdate(msg.githubRepo, msg.githubBranch));
    }
  })();
  return true;
});
