const statusPill = document.getElementById("statusPill");
const settingsBtn = document.getElementById("settingsBtn");
const langBtn = document.getElementById("langBtn");
const langMenu = document.getElementById("langMenu");
const langOpts = Array.from(document.querySelectorAll(".lang-opt"));
const backBtn = document.getElementById("backBtn");
const mainView = document.getElementById("mainView");
const settingsView = document.getElementById("settingsView");

const ispFavicon = document.getElementById("ispFavicon");
const subtitleText = document.getElementById("subtitleText");

const toggleBtn = document.getElementById("toggleBtn");
const retuneBtn = document.getElementById("retuneBtn");
const checkBtn = document.getElementById("checkBtn");
const busyBox = document.getElementById("busyBox");
const busyText = document.getElementById("busyText");
const errorBox = document.getElementById("errorBox");

const strategyText = document.getElementById("strategyText");
const tgTunnelText = document.getElementById("tgTunnelText");
const customSummaryText = document.getElementById("customSummaryText");
const probesSection = document.getElementById("probesSection");
const probesList = document.getElementById("probesList");
const customProbesSection = document.getElementById("customProbesSection");
const customProbesList = document.getElementById("customProbesList");

const dnsModeSelect = document.getElementById("dnsModeSelect");
const enableTgCheck = document.getElementById("enableTgCheck");
const tgModeSelect = document.getElementById("tgModeSelect");
const tgProxyInput = document.getElementById("tgProxyInput");
const customRouteSelect = document.getElementById("customRouteSelect");
const customDomainInput = document.getElementById("customDomainInput");
const addDomainBtn = document.getElementById("addDomainBtn");
const customDomainsText = document.getElementById("customDomainsText");
const githubRepoInput = document.getElementById("githubRepoInput");
const autoUpdateCheck = document.getElementById("autoUpdateCheck");
const versionBadge = document.getElementById("versionBadge");
const updateStatusText = document.getElementById("updateStatusText");
const updateBanner = document.getElementById("updateBanner");
const checkUpdateBtn = document.getElementById("checkUpdateBtn");
const applyUpdateBtn = document.getElementById("applyUpdateBtn");
const saveSettingsBtn = document.getElementById("saveSettingsBtn");
const resetCustomBtn = document.getElementById("resetCustomBtn");
const settingsSavedNote = document.getElementById("settingsSavedNote");

let isSettingsOpen = false;
let currentLang = "ru";

const ISP_RU_NAMES = {
  Rostelecom: "Ростелеком",
  "Dom.ru": "Дом.ру",
  MTS: "МТС",
  Beeline: "Билайн",
  MegaFon: "МегаФон",
  TTK: "ТТК",
  Sibset: "Сибсети",
  Novotelecom: "Новотелеком",
  AKADO: "АКАДО",
  Ufanet: "Уфанет"
};

const I18N = {
  ru: {
    isolatedBypass: "Изолированный обход",
    pillBusy: "Настройка...",
    pillOn: "Активен",
    pillOff: "Выключен",
    busyDefault: "Подбор стратегии...",
    toggleOn: "Выключить",
    toggleOff: "Включить обход",
    strategyDefault: "Автоподбор по мин. пингу",
    tgDisabled: "Отключён (в настройках ⚙)",
    tgDefault: "Авто (WARP / Nova 1370)",
    customNone: "Нет (настроить в ⚙)",
    customCountSuffix: "шт.",
    routeAuto: "Авто",
    routeByedpi: "ByeDPI",
    routeTunnel: "WARP/SOCKS5",
    ms: "мс",
    probeError: "ошибка",
    probeNeedSocks: "нужен SOCKS5",
    settingsTooltip: "Настройки подключений и адресов",
    langTooltip: "Язык / Language",
    addTooltip: "Добавить в список",
    tgProxyPlaceholder: "Авто (оставьте пустым)",
    customInputPlaceholder: "напр. rutracker.org или x.com",
    rowYtDc: "YouTube / Discord:",
    rowTg: "Telegram:",
    rowCustom: "Свои адреса:",
    rowOther: "Остальные сайты:",
    rowOtherVal: "Напрямую (не затрагиваются)",
    retuneBtn: "Переподбрать стратегию",
    checkBtn: "Проверить узлы",
    probesTitle: "Проверка узлов",
    customProbesTitle: "Дополнительные адреса",
    settingsTitle: "Настройки подключений и адресов",
    backBtn: "← Назад",
    dnsLabel: "DNS для обхода",
    dnsAuto: "Авто (8.8.8.8 → 1.1.1.1)",
    dnsGoogle: "Google DNS (8.8.8.8)",
    dnsCf: "Cloudflare (1.1.1.1)",
    dnsQuad9: "Quad9 (9.9.9.9)",
    dnsSys: "Системный DNS Windows",
    enableTgLabel: "Поднимать SOCKS5/WARP прокси для Telegram",
    enableTgHint: "Если снять галочку, встроенный WARP (usque) не запускается, проверка Telegram отключается, а домены Telegram идут напрямую.",
    tgModeLabel: "Режим подключения Telegram",
    tgModeAuto: "Авто (мин. пинг: WARP / Nova 1370)",
    tgModeH3: "Встроенный WARP HTTP/3",
    tgModeH2: "Встроенный WARP HTTP/2",
    tgModeNova: "Nova SOCKS5 (127.0.0.1:1370)",
    tgModeCustom: "Свой SOCKS5 ниже",
    tgProxyLabel: "Свой SOCKS5 (host:port, опционально)",
    customRouteLabel: "Доп. адреса — как пускать через прокси",
    customRouteAuto: "Авто (ByeDPI → если недоступен, WARP/SOCKS5)",
    customRouteByedpi: "Только локальный ByeDPI (от DPI)",
    customRouteTunnel: "Только туннель WARP / SOCKS5 (от IP-блока)",
    customAddLabel: "Добавить адрес, если сайт недоступен",
    customListLabel: "Список своих доменов (по одному в строке)",
    customListHint: "Эти адреса пойдут через прокси расширения (остальной интернет — напрямую).",
    savedNote: "Настройки сохранены и применены!",
    saveBtn: "Сохранить и применить",
    clearBtn: "Очистить адреса",
    githubTitle: "Обновления с GitHub",
    githubRepoLabel: "Репозиторий (owner/repo или URL)",
    githubRepoPlaceholder: "username/Ren-BrowserFix",
    autoUpdateLabel: "Автопроверка обновлений с GitHub",
    checkUpdateBtn: "Проверить",
    applyUpdateBtn: "Обновить с GitHub",
    updNoRepo: "Укажите GitHub-репозиторий (owner/repo) или запустите Publish_To_GitHub.bat",
    updUpToDate: "Установлена актуальная версия",
    updAvailPrefix: "Доступна новая версия",
    updUpdated: "Обновлено с GitHub! Расширение перезагружается...",
    updErr: "Не удалось проверить обновления",
    updBannerPrefix: "Доступно обновление"
  },
  en: {
    isolatedBypass: "Isolated bypass",
    pillBusy: "Tuning...",
    pillOn: "Active",
    pillOff: "Off",
    busyDefault: "Finding strategy...",
    toggleOn: "Disable",
    toggleOff: "Enable bypass",
    strategyDefault: "Auto (lowest ping)",
    tgDisabled: "Disabled (in settings ⚙)",
    tgDefault: "Auto (WARP / Nova 1370)",
    customNone: "None (configure in ⚙)",
    customCountSuffix: "sites",
    routeAuto: "Auto",
    routeByedpi: "ByeDPI",
    routeTunnel: "WARP/SOCKS5",
    ms: "ms",
    probeError: "error",
    probeNeedSocks: "SOCKS5 needed",
    settingsTooltip: "Connection & domain settings",
    langTooltip: "Language / Язык",
    addTooltip: "Add to list",
    tgProxyPlaceholder: "Auto (leave empty)",
    customInputPlaceholder: "e.g. rutracker.org or x.com",
    rowYtDc: "YouTube / Discord:",
    rowTg: "Telegram:",
    rowCustom: "Custom sites:",
    rowOther: "Other websites:",
    rowOtherVal: "Direct (untouched)",
    retuneBtn: "Re-tune strategy",
    checkBtn: "Check nodes",
    probesTitle: "Node check",
    customProbesTitle: "Custom domains",
    settingsTitle: "Connection & domain settings",
    backBtn: "← Back",
    dnsLabel: "Bypass DNS",
    dnsAuto: "Auto (8.8.8.8 → 1.1.1.1)",
    dnsGoogle: "Google DNS (8.8.8.8)",
    dnsCf: "Cloudflare (1.1.1.1)",
    dnsQuad9: "Quad9 (9.9.9.9)",
    dnsSys: "Windows System DNS",
    enableTgLabel: "Run SOCKS5/WARP proxy for Telegram",
    enableTgHint: "When unchecked, built-in WARP (usque) is not started, Telegram probing is skipped, and Telegram domains connect directly.",
    tgModeLabel: "Telegram connection mode",
    tgModeAuto: "Auto (lowest ping: WARP / Nova 1370)",
    tgModeH3: "Built-in WARP HTTP/3",
    tgModeH2: "Built-in WARP HTTP/2",
    tgModeNova: "Nova SOCKS5 (127.0.0.1:1370)",
    tgModeCustom: "Custom SOCKS5 below",
    tgProxyLabel: "Custom SOCKS5 (host:port, optional)",
    customRouteLabel: "Custom sites — proxy routing mode",
    customRouteAuto: "Auto (ByeDPI → fallback WARP/SOCKS5)",
    customRouteByedpi: "Local ByeDPI only (DPI bypass)",
    customRouteTunnel: "WARP / SOCKS5 tunnel only (IP block)",
    customAddLabel: "Add domain if website is unavailable",
    customListLabel: "Custom domains list (one per line)",
    customListHint: "Only these domains use the extension proxy (all other traffic goes direct).",
    savedNote: "Settings saved and applied!",
    saveBtn: "Save & apply",
    clearBtn: "Clear list",
    githubTitle: "GitHub Updates",
    githubRepoLabel: "Repository (owner/repo or URL)",
    githubRepoPlaceholder: "username/Ren-BrowserFix",
    autoUpdateLabel: "Auto-check updates from GitHub",
    checkUpdateBtn: "Check",
    applyUpdateBtn: "Update from GitHub",
    updNoRepo: "Enter a GitHub repository (owner/repo) or run Publish_To_GitHub.bat",
    updUpToDate: "You are on the latest version",
    updAvailPrefix: "New version available",
    updUpdated: "Updated from GitHub! Reloading extension...",
    updErr: "Failed to check for updates",
    updBannerPrefix: "Update available"
  }
};

function applyLanguageStatic(lang) {
  currentLang = lang === "en" ? "en" : "ru";
  document.documentElement.lang = currentLang;
  const t = I18N[currentLang];
  for (const el of document.querySelectorAll("[data-i18n]")) {
    const key = el.getAttribute("data-i18n");
    if (key && t[key] !== undefined) {
      el.textContent = t[key];
    }
  }
  settingsBtn.title = t.settingsTooltip;
  langBtn.title = t.langTooltip;
  addDomainBtn.title = t.addTooltip;
  tgProxyInput.placeholder = t.tgProxyPlaceholder;
  customDomainInput.placeholder = t.customInputPlaceholder;
  githubRepoInput.placeholder = t.githubRepoPlaceholder;
  for (const opt of langOpts) {
    opt.classList.toggle("active", opt.dataset.lang === currentLang);
  }
}

function normalizeDomain(raw) {
  let s = String(raw || "").trim().toLowerCase();
  if (!s) return "";
  const schemeIdx = s.indexOf("://");
  if (schemeIdx >= 0) s = s.slice(schemeIdx + 3);
  s = s.split("/")[0].split("?")[0].split("#")[0];
  if (s.startsWith("*.")) s = s.slice(2);
  else if (s.startsWith(".")) s = s.slice(1);
  const colIdx = s.lastIndexOf(":");
  if (colIdx > 0 && /^\d+$/.test(s.slice(colIdx + 1))) {
    s = s.slice(0, colIdx);
  }
  s = s.trim();
  if (!s || s.includes(" ") || (!s.includes(".") && s !== "localhost")) return "";
  return s;
}

function parseDomainsText(text) {
  const seen = new Set();
  for (const part of String(text || "").split(/[\r\n,;]+/)) {
    const d = normalizeDomain(part);
    if (d) seen.add(d);
  }
  return Array.from(seen);
}

function syncTgControlsDisabled() {
  const disabled = !enableTgCheck.checked;
  tgModeSelect.disabled = disabled;
  tgProxyInput.disabled = disabled;
}

function setSettingsOpen(open) {
  isSettingsOpen = open;
  mainView.classList.toggle("hidden", open);
  settingsView.classList.toggle("hidden", !open);
  settingsBtn.classList.toggle("active", open);
  settingsSavedNote.classList.add("hidden");
  langMenu.classList.add("hidden");
}

function renderProbesList(ul, section, probes) {
  const t = I18N[currentLang];
  const list = Array.isArray(probes) ? probes : [];
  if (list.length === 0) {
    section.classList.add("hidden");
    return;
  }
  section.classList.remove("hidden");
  ul.innerHTML = "";
  for (const p of list) {
    const li = document.createElement("li");
    li.className = "probe-item";

    const left = document.createElement("span");
    left.className = "probe-left";
    const dot = document.createElement("span");
    dot.className = `dot ${p.ok ? "dot-ok" : "dot-fail"}`;
    const name = document.createElement("span");
    name.textContent = p.label;
    left.appendChild(dot);
    left.appendChild(name);

    const ms = document.createElement("span");
    ms.className = "probe-ms";
    if (p.ok) {
      const tag = p.detail && p.detail !== "TLSv1.3" ? `${p.detail} · ` : "";
      ms.textContent = `${tag}${p.ms} ${t.ms}`;
    } else {
      ms.textContent = p.detail && p.detail.includes("SOCKS5") ? t.probeNeedSocks : t.probeError;
    }
    if (!p.ok && p.detail) {
      ms.title = p.detail;
    }

    li.appendChild(left);
    li.appendChild(ms);
    ul.appendChild(li);
  }
}

function formatIspName(rawName, lang) {
  if (!rawName) return "";
  if (lang === "ru" && ISP_RU_NAMES[rawName]) return ISP_RU_NAMES[rawName];
  return rawName;
}

function render(state) {
  if (!state) return;
  applyLanguageStatic(state.lang || currentLang);
  const t = I18N[currentLang];

  const dispIsp = formatIspName(state.ispName, currentLang);
  if (dispIsp) {
    subtitleText.textContent = `${dispIsp} · ${t.isolatedBypass}`;
  } else {
    subtitleText.textContent = t.isolatedBypass;
  }
  if (state.ispIcon && typeof state.ispIcon === "string" && state.ispIcon.startsWith("data:image/")) {
    if (ispFavicon.src !== state.ispIcon) ispFavicon.src = state.ispIcon;
    ispFavicon.classList.remove("hidden");
  } else {
    ispFavicon.classList.add("hidden");
  }

  if (state.busy) {
    statusPill.textContent = t.pillBusy;
    statusPill.className = "pill pill-busy";
    busyBox.classList.remove("hidden");
    busyText.textContent = state.busyText || t.busyDefault;
  } else if (state.enabled) {
    statusPill.textContent = t.pillOn;
    statusPill.className = "pill pill-on";
    busyBox.classList.add("hidden");
  } else {
    statusPill.textContent = t.pillOff;
    statusPill.className = "pill pill-off";
    busyBox.classList.add("hidden");
  }

  toggleBtn.disabled = Boolean(state.busy);
  retuneBtn.disabled = Boolean(state.busy);
  checkBtn.disabled = Boolean(state.busy) || !state.enabled;
  saveSettingsBtn.disabled = Boolean(state.busy);

  if (state.enabled) {
    toggleBtn.textContent = t.toggleOn;
    toggleBtn.classList.add("is-on");
  } else {
    toggleBtn.textContent = t.toggleOff;
    toggleBtn.classList.remove("is-on");
  }

  if (state.strategyTitle) {
    strategyText.textContent = state.avgMs
      ? `${state.strategyTitle} (~${state.avgMs} ${t.ms})`
      : state.strategyTitle;
  } else {
    strategyText.textContent = t.strategyDefault;
  }

  const tgEnabled = state.enableTelegramTunnel !== false;
  if (!tgEnabled) {
    tgTunnelText.textContent = t.tgDisabled;
  } else if (state.tgTunnelTitle) {
    tgTunnelText.textContent = state.tgAvgMs
      ? `${state.tgTunnelTitle} (~${state.tgAvgMs} ${t.ms})`
      : state.tgTunnelTitle;
  } else {
    tgTunnelText.textContent = t.tgDefault;
  }

  const customList = Array.isArray(state.customDomains) ? state.customDomains : [];
  const routeText = state.customRoute === "tunnel" ? t.routeTunnel : state.customRoute === "byedpi" ? t.routeByedpi : t.routeAuto;
  customSummaryText.textContent = customList.length > 0
    ? `${customList.length} ${t.customCountSuffix} (${routeText})`
    : t.customNone;

  if (document.activeElement !== enableTgCheck) enableTgCheck.checked = tgEnabled;
  syncTgControlsDisabled();
  if (document.activeElement !== dnsModeSelect && state.dnsMode) dnsModeSelect.value = state.dnsMode;
  if (document.activeElement !== tgModeSelect && state.tgMode) tgModeSelect.value = state.tgMode;
  if (document.activeElement !== tgProxyInput && typeof state.telegramProxy === "string") tgProxyInput.value = state.telegramProxy;
  if (document.activeElement !== customRouteSelect && state.customRoute) customRouteSelect.value = state.customRoute;
  if (document.activeElement !== customDomainsText) customDomainsText.value = customList.join("\n");
  if (document.activeElement !== githubRepoInput && typeof state.githubRepo === "string") githubRepoInput.value = state.githubRepo;
  if (document.activeElement !== autoUpdateCheck) autoUpdateCheck.checked = state.autoCheckUpdates !== false;

  const locVer = state.localVersion || "1.5.0";
  versionBadge.textContent = `v${locVer}`;
  checkUpdateBtn.disabled = Boolean(state.busy);
  applyUpdateBtn.disabled = Boolean(state.busy) || !String(githubRepoInput.value || state.githubRepo || "").trim();

  if (state.updateAvailable && state.remoteVersion) {
    updateBanner.textContent = `${t.updBannerPrefix}: v${state.remoteVersion} → ⚙`;
    updateBanner.classList.remove("hidden");
  } else {
    updateBanner.classList.add("hidden");
  }

  if (state.updateStatus === "avail" && state.remoteVersion) {
    updateStatusText.textContent = `${t.updAvailPrefix}: v${state.remoteVersion}`;
  } else if (state.updateStatus === "upToDate") {
    updateStatusText.textContent = `${t.updUpToDate} (v${locVer})`;
  } else if (state.updateStatus === "updated") {
    updateStatusText.textContent = t.updUpdated;
  } else if (state.updateStatus === "noRepo") {
    updateStatusText.textContent = t.updNoRepo;
  } else if (state.updateStatus === "err") {
    updateStatusText.textContent = t.updErr;
  } else {
    updateStatusText.textContent = "";
  }

  if (state.error) {
    errorBox.textContent = state.error;
    errorBox.classList.remove("hidden");
  } else {
    errorBox.classList.add("hidden");
  }

  renderProbesList(probesList, probesSection, state.probes);
  renderProbesList(customProbesList, customProbesSection, state.customProbes);
}

function sendCmd(cmd, extra = {}, cb) {
  chrome.runtime.sendMessage({ cmd, ...extra }, (resp) => {
    if (!chrome.runtime.lastError && resp) {
      render(resp);
      if (cb) cb(resp);
    }
  });
}

function addDomainFromInput() {
  const list = parseDomainsText(customDomainsText.value);
  const added = parseDomainsText(customDomainInput.value);
  if (added.length === 0) return;
  for (const d of added) {
    if (!list.includes(d)) list.push(d);
  }
  customDomainsText.value = list.join("\n");
  customDomainInput.value = "";
}

settingsBtn.addEventListener("click", () => setSettingsOpen(!isSettingsOpen));
backBtn.addEventListener("click", () => setSettingsOpen(false));
toggleBtn.addEventListener("click", () => sendCmd("toggle"));
retuneBtn.addEventListener("click", () => sendCmd("retune"));
checkBtn.addEventListener("click", () => sendCmd("check"));

langBtn.addEventListener("click", (e) => {
  e.stopPropagation();
  langMenu.classList.toggle("hidden");
});

for (const opt of langOpts) {
  opt.addEventListener("click", (e) => {
    e.stopPropagation();
    const chosen = opt.dataset.lang === "en" ? "en" : "ru";
    langMenu.classList.add("hidden");
    sendCmd("set_lang", { lang: chosen });
  });
}

document.addEventListener("click", (e) => {
  if (!langMenu.classList.contains("hidden") && !langMenu.contains(e.target) && e.target !== langBtn) {
    langMenu.classList.add("hidden");
  }
});

function saveAndApplySettings(showSavedBanner = true) {
  addDomainFromInput();
  const customDomains = parseDomainsText(customDomainsText.value);
  customDomainsText.value = customDomains.join("\n");
  sendCmd(
    "apply_settings",
    {
      dnsMode: dnsModeSelect.value,
      enableTelegramTunnel: enableTgCheck.checked,
      tgMode: tgModeSelect.value,
      telegramProxy: tgProxyInput.value.trim(),
      customRoute: customRouteSelect.value,
      customDomains,
      githubRepo: githubRepoInput.value.trim(),
      autoCheckUpdates: autoUpdateCheck.checked
    },
    () => {
      if (showSavedBanner) {
        settingsSavedNote.classList.remove("hidden");
        setTimeout(() => settingsSavedNote.classList.add("hidden"), 2500);
      }
    }
  );
}

addDomainBtn.addEventListener("click", addDomainFromInput);
enableTgCheck.addEventListener("change", () => {
  syncTgControlsDisabled();
  saveAndApplySettings(true);
});
tgModeSelect.addEventListener("change", () => {
  if (enableTgCheck.checked && (tgModeSelect.value !== "custom" || tgProxyInput.value.trim())) {
    saveAndApplySettings(true);
  }
});
updateBanner.addEventListener("click", () => setSettingsOpen(true));
checkUpdateBtn.addEventListener("click", () => {
  sendCmd("check_update", { githubRepo: githubRepoInput.value.trim() });
});
applyUpdateBtn.addEventListener("click", () => {
  sendCmd("apply_update", { githubRepo: githubRepoInput.value.trim() });
});
customDomainInput.addEventListener("keydown", (e) => {
  if (e.key === "Enter") {
    e.preventDefault();
    addDomainFromInput();
  }
});

resetCustomBtn.addEventListener("click", () => {
  customDomainsText.value = "";
  customDomainInput.value = "";
});

saveSettingsBtn.addEventListener("click", () => saveAndApplySettings(true));

chrome.storage.onChanged.addListener((_changes, area) => {
  if (area === "local") {
    sendCmd("get_state");
  }
});

applyLanguageStatic("ru");
sendCmd("get_state");
