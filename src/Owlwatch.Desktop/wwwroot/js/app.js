"use strict";

(function () {
  var bridge = window.OwlBridge;
  var media = window.OwlMedia;
  var enhancerLib = window.OwlEnhancer;

  var localCameraIdleMs = 60000;

  var state = {
    screen: "home",
    broadcastMode: "lan",
    viewerMode: "lan",
    localIp: "",
    selectedBtBroadcast: null,
    btModalContext: "viewer",
    vSelectedBtAddress: "",
    vSelectedBtName: "",
    vSelectedBtDevice: null,
    lanPeers: new Map(),
    history: {
      lan: [],
      remote: [],
      bluetooth: []
    },
    activeBroadcast: null,
    localBroadcastId: "",
    broadcastViewerCount: 0,
    broadcastFrameTimes: [],
    viewerConnected: false,
    viewerRotation: 0,
    viewerFlashOn: false,
    viewerBtQuality: "SD",
    viewerFrameTimes: [],
    renderGen: 0,
    drawnGen: 0,
    tieneDiaga: {
      paired: false,
      deviceLabel: ""
    },
    settings: {
      startWithWindows: false,
      minimizeToTray: false,
      hardwareAcceleration: true,
      micDeviceId: "",
      speakerDeviceId: "",
      deviceRole: "both",
      customBackgroundDataUrl: "",
      pinLocalSettings: false,
      pinnedLocalPin: "",
      pinRemoteSettings: false,
      pinnedRemotePin: "",
      pinnedRemoteEndpoint: "",
      imageEnhancementEnabled: true,
      imageEnhancementPreset: "balanced",
      imageEnhancementSharpness: 60,
      imageEnhancementDenoise: 40,
      imageEnhancementLowLight: 35,
      imageEnhancementAllQualities: true,
      fpsLimitUnlocked: false,
      sdMaxFps: 15,
      hdMaxFps: 20,
      fhdMaxFps: 20,
      defaultQuality: "sd",
      tieneDiagaUnlocked: false
    },
    aboutTapCount: 0,
    aboutTapTimer: null,
    toastTimer: null,
    pendingOtaRelease: null
  };

  var el = {};
  var halfDuplex = null;
  var viewerEnhancer = null;
  var AI_PRESETS = {
    balanced: { sharpness: 60, denoise: 40, lowLight: 35 },
    sharp: { sharpness: 88, denoise: 35, lowLight: 40 },
    lowlight: { sharpness: 55, denoise: 65, lowLight: 75 }
  };

  function bindElements() {
    el.appWindow = document.getElementById("appWindow");
    el.titlebarDrag = document.getElementById("titlebar-drag");
    el.btnWinMin = document.getElementById("btn-win-min");
    el.btnWinMax = document.getElementById("btn-win-max");
    el.btnWinClose = document.getElementById("btn-win-close");
    el.btnOpenSettings = document.getElementById("btn-open-settings");

    el.screens = {
      home: document.getElementById("screen-home"),
      broadcastSetup: document.getElementById("screen-broadcaster-setup"),
      broadcastActive: document.getElementById("screen-broadcast-active"),
      viewerSetup: document.getElementById("screen-viewer-setup"),
      viewerLive: document.getElementById("screen-viewer-live")
    };

    el.btnRoleBroadcast = document.getElementById("btn-role-broadcast");
    el.btnRoleViewer = document.getElementById("btn-role-viewer");
    el.backButtons = Array.prototype.slice.call(document.querySelectorAll(".btn-back[data-nav]"));

    // Broadcaster setup
    el.bModeTabs = Array.prototype.slice.call(document.querySelectorAll(".mode-tab[data-bmode]"));
    el.cameraSelect = document.getElementById("broadcast-camera-select");
    el.bPaneLan = document.getElementById("b-pane-lan");
    el.bPaneRemote = document.getElementById("b-pane-remote");
    el.bPaneBluetooth = document.getElementById("b-pane-bluetooth");
    el.bLanPin = document.getElementById("broadcast-lan-pin");
    el.bLanPort = document.getElementById("broadcast-lan-port");
    el.btnGenLanPin = document.getElementById("btn-gen-lan-pin");
    el.bPinLocalLock = document.getElementById("b-pin-local-lock");
    el.bLanIp = document.getElementById("broadcast-lan-ip");
    el.btnCopyLan = document.getElementById("btn-copy-lan");
    el.bRemotePin = document.getElementById("broadcast-remote-pin");
    el.bRemotePort = document.getElementById("broadcast-remote-port");
    el.btnGenRemotePin = document.getElementById("btn-gen-remote-pin");
    el.bPinRemoteLock = document.getElementById("b-pin-remote-lock");
    el.bRemoteIp = document.getElementById("broadcast-remote-ip");
    el.btnRefreshRemoteIp = document.getElementById("btn-refresh-remote-ip");
    el.btnShareRemoteIp = document.getElementById("btn-share-remote-ip");
    el.btnBOpenBtPaired = document.getElementById("btn-b-open-bt-paired");
    el.btnBOpenBtNew = document.getElementById("btn-b-open-bt-new");
    el.bBtTarget = document.getElementById("broadcast-bt-target");
    el.btnBBtClear = document.getElementById("btn-b-bt-clear");
    el.btnStartBroadcast = document.getElementById("btn-start-broadcast");

    // Hidden TieneDiaga Panel card
    el.tdPanelCard = document.getElementById("td-panel-card");
    el.tdStatusPill = document.getElementById("td-status-pill");
    el.tdUnpairedForm = document.getElementById("td-unpaired-form");
    el.tdPairCode = document.getElementById("td-pair-code");
    el.btnTdClaim = document.getElementById("btn-td-claim");
    el.tdPairedInfo = document.getElementById("td-paired-info");
    el.tdPairedLabel = document.getElementById("td-paired-label");
    el.btnTdUnpair = document.getElementById("btn-td-unpair");

    // Active broadcast (#000000)
    el.bcActiveMode = document.getElementById("bc-active-mode");
    el.bcActiveEndpoint = document.getElementById("bc-active-endpoint");
    el.bcActiveViewers = document.getElementById("bc-active-viewers");
    el.bcActiveFps = document.getElementById("bc-active-fps");
    el.btnRenewLanId = document.getElementById("btn-renew-lan-id");
    el.btnRenewActiveLanId = document.getElementById("btn-renew-active-lan-id");
    el.btnStopBroadcast = document.getElementById("btn-stop-broadcast");

    // Viewer setup & history panels
    el.vModeTabs = Array.prototype.slice.call(document.querySelectorAll(".mode-tab[data-vmode]"));
    el.vPaneLan = document.getElementById("v-pane-lan");
    el.vPaneRemote = document.getElementById("v-pane-remote");
    el.vPaneBluetooth = document.getElementById("v-pane-bluetooth");
    el.vLanList = document.getElementById("viewer-lan-list");
    el.vLanHost = document.getElementById("viewer-lan-host");
    el.vLanPin = document.getElementById("viewer-lan-pin");
    el.btnViewerConnectLan = document.getElementById("btn-viewer-connect-lan");
    el.lanHistoryList = document.getElementById("lan-history-list");
    el.btnClearLanHistory = document.getElementById("btn-clear-lan-history");

    el.vRemoteHost = document.getElementById("viewer-remote-host");
    el.btnPasteRemote = document.getElementById("btn-paste-remote");
    el.vRemotePin = document.getElementById("viewer-remote-pin");
    el.btnViewerConnectRemote = document.getElementById("btn-viewer-connect-remote");
    el.remoteHistoryList = document.getElementById("remote-history-list");
    el.btnClearRemoteHistory = document.getElementById("btn-clear-remote-history");

    el.btnVOpenBtPaired = document.getElementById("btn-v-open-bt-paired");
    el.btnVOpenBtNew = document.getElementById("btn-v-open-bt-new");
    el.btPairedModal = document.getElementById("btPairedModal");
    el.btPairedSubtitle = document.getElementById("bt-paired-subtitle");
    el.btPairedModalList = document.getElementById("bt-paired-modal-list");
    el.btnBtPairedRefresh = document.getElementById("btn-bt-paired-refresh");
    el.btnBtPairedClose = document.getElementById("btn-bt-paired-close");
    el.btPairedBroadcastFooter = document.getElementById("bt-paired-broadcast-footer");
    el.btnBtPairedAny = document.getElementById("btn-bt-paired-any");
    el.btNewDeviceModal = document.getElementById("btNewDeviceModal");
    el.btScanBanner = document.getElementById("bt-scan-banner");
    el.btNearbyList = document.getElementById("bt-nearby-list");
    el.btnBtScanRefresh = document.getElementById("btn-bt-scan-refresh");
    el.btnBtNewClose = document.getElementById("btn-bt-new-close");
    el.btnBtOsSettings = document.getElementById("btn-bt-os-settings");
    el.vBtName = document.getElementById("viewer-bt-name");
    el.btnViewerConnectBt = document.getElementById("btn-viewer-connect-bt");
    el.btHistoryList = document.getElementById("bt-history-list");
    el.btnClearBtHistory = document.getElementById("btn-clear-bt-history");

    // Live viewer
    el.viewerStage = document.getElementById("viewer-stage");
    el.viewerCanvas = document.getElementById("viewer-canvas");
    el.hudModeLabel = document.getElementById("hud-mode-label");
    el.hudFps = document.getElementById("hud-fps");
    el.hudRes = document.getElementById("hud-res");
    el.hudAiBadge = document.getElementById("hud-ai-badge");
    el.hudBatteryVal = document.getElementById("hud-battery-val");
    el.hudChargingIcon = document.getElementById("hud-charging-icon");
    el.micBanner = document.getElementById("mic-banner");
    el.viewerWaiting = document.getElementById("viewer-waiting");
    el.viewerWaitingTitle = document.getElementById("viewer-waiting-title");
    el.viewerWaitingSub = document.getElementById("viewer-waiting-sub");
    el.dockAudio = document.getElementById("dock-audio");
    el.dockMic = document.getElementById("dock-mic");
    el.dockFlash = document.getElementById("dock-flash");
    el.dockAiEnhance = document.getElementById("dock-ai-enhance");
    el.dockBtQuality = document.getElementById("dock-bt-quality");
    el.dockBtQualityLabel = document.getElementById("dock-bt-quality-label");
    el.dockRotate = document.getElementById("dock-rotate");
    el.dockRotateLabel = document.getElementById("dock-rotate-label");
    el.dockFullscreen = document.getElementById("dock-fullscreen");
    el.dockDisconnect = document.getElementById("dock-disconnect");

    // Settings modal & Master Password modal
    el.settingsModal = document.getElementById("settings-modal");
    el.btnCloseSettings = document.getElementById("btn-close-settings");
    el.roleButtons = Array.prototype.slice.call(document.querySelectorAll(".seg-btn[data-role]"));
    el.bgStatusText = document.getElementById("bg-status-text");
    el.btnPickBg = document.getElementById("btn-pick-bg");
    el.btnResetBg = document.getElementById("btn-reset-bg");
    el.setAiEnhance = document.getElementById("set-ai-enhance");
    el.aiPresetButtons = Array.prototype.slice.call(document.querySelectorAll(".seg-btn[data-ai-preset]"));
    el.aiEnhanceControls = document.getElementById("ai-enhance-controls");
    el.setAiSharpness = document.getElementById("set-ai-sharpness");
    el.valAiSharpness = document.getElementById("val-ai-sharpness");
    el.setAiDenoise = document.getElementById("set-ai-denoise");
    el.valAiDenoise = document.getElementById("val-ai-denoise");
    el.setAiLowLight = document.getElementById("set-ai-lowlight");
    el.valAiLowLight = document.getElementById("val-ai-lowlight");
    el.setFpsUnlocker = document.getElementById("set-fps-unlocker");
    el.fpsCapControls = document.getElementById("fps-cap-controls");
    el.setSdMaxFps = document.getElementById("set-sd-max-fps");
    el.valSdMaxFps = document.getElementById("val-sd-max-fps");
    el.setHdMaxFps = document.getElementById("set-hd-max-fps");
    el.valHdMaxFps = document.getElementById("val-hd-max-fps");
    el.setFhdMaxFps = document.getElementById("set-fhd-max-fps");
    el.valFhdMaxFps = document.getElementById("val-fhd-max-fps");
    el.setMicSelect = document.getElementById("set-mic-select");
    el.setSpeakerSelect = document.getElementById("set-speaker-select");
    el.setStartWindows = document.getElementById("set-start-windows");
    el.setMinimizeTray = document.getElementById("set-minimize-tray");
    el.setHwAccel = document.getElementById("set-hw-accel");
    el.aboutVersionCard = document.getElementById("aboutVersionCard");
    el.btnHideTdPanel = document.getElementById("btn-hide-td-panel");
    el.otaStatusText = document.getElementById("ota-status-text");
    el.btnOtaCheck = document.getElementById("btn-ota-check");
    el.otaDownloadRow = document.getElementById("ota-download-row");
    el.otaLatestVer = document.getElementById("ota-latest-ver");
    el.btnOtaDownload = document.getElementById("btn-ota-download");

    el.masterPasswordModal = document.getElementById("masterPasswordModal");
    el.masterPwForm = document.getElementById("master-pw-form");
    el.masterPwInput = document.getElementById("master-password-input");
    el.btnMasterPwClose = document.getElementById("btn-master-pw-close");
    el.btnMasterPwCancel = document.getElementById("btn-master-pw-cancel");
    el.btnMasterPwSubmit = document.getElementById("btn-master-pw-submit");

    el.toast = document.getElementById("app-toast");
  }

  function showToast(msg) {
    if (!el.toast) return;
    el.toast.textContent = msg;
    el.toast.hidden = false;
    if (state.toastTimer) clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(function () {
      el.toast.hidden = true;
    }, 3000);
  }

  function modeLabel(mode) {
    if (mode === "bluetooth") return "Bluetooth Modu";
    if (mode === "remote") return "Uzaktan İzleme";
    return "Kapalı Devre";
  }

  function formatHistoryTime(ts) {
    if (!ts) return "";
    var ms = typeof ts === "number" ? (ts > 1e12 ? ts : ts * 1000) : Date.parse(ts);
    if (isNaN(ms)) return "";
    var diffSec = Math.max(0, Math.floor((Date.now() - ms) / 1000));
    if (diffSec < 60) return "Az önce";
    var diffMin = Math.floor(diffSec / 60);
    if (diffMin < 60) return diffMin + " dk önce";
    var diffHour = Math.floor(diffMin / 60);
    if (diffHour < 24) return diffHour + " sa önce";
    return new Date(ms).toLocaleDateString("tr-TR");
  }

  function applyDeviceRole(role) {
    var normalized = (role === "viewer" || role === "broadcaster") ? role : "both";
    state.settings.deviceRole = normalized;

    el.roleButtons.forEach(function (btn) {
      var active = btn.getAttribute("data-role") === normalized;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-pressed", active ? "true" : "false");
    });

    el.btnRoleBroadcast.hidden = normalized === "viewer";
    el.btnRoleViewer.hidden = normalized === "broadcaster";
  }

  function applyCustomBackground(dataUrl) {
    var url = typeof dataUrl === "string" ? dataUrl.trim() : "";
    state.settings.customBackgroundDataUrl = url;

    if (url && /^data:image\/[a-zA-Z0-9.+-]+;base64,/i.test(url)) {
      document.documentElement.style.setProperty("--custom-bg-image", 'url("' + url + '")');
      el.appWindow.classList.add("has-custom-bg");
      el.bgStatusText.textContent = "Özel arka plan resmi aktif.";
    } else {
      document.documentElement.style.setProperty("--custom-bg-image", "none");
      el.appWindow.classList.remove("has-custom-bg");
      el.bgStatusText.textContent = "Varsayılan koyu tema aktif.";
    }
  }

  function getEnhancementConfig() {
    return {
      enabled: state.settings.imageEnhancementEnabled !== false,
      sharpness: Number(state.settings.imageEnhancementSharpness ?? 60),
      denoise: Number(state.settings.imageEnhancementDenoise ?? 40),
      lowLight: Number(state.settings.imageEnhancementLowLight ?? 35)
    };
  }

  function applyEnhancementUI() {
    var cfg = getEnhancementConfig();
    var preset = state.settings.imageEnhancementPreset || "balanced";

    if (el.setAiEnhance) el.setAiEnhance.checked = cfg.enabled;
    if (el.aiEnhanceControls) el.aiEnhanceControls.classList.toggle("is-disabled", !cfg.enabled);
    if (el.setAiSharpness) el.setAiSharpness.value = String(cfg.sharpness);
    if (el.valAiSharpness) el.valAiSharpness.textContent = cfg.sharpness + "%";
    if (el.setAiDenoise) el.setAiDenoise.value = String(cfg.denoise);
    if (el.valAiDenoise) el.valAiDenoise.textContent = cfg.denoise + "%";
    if (el.setAiLowLight) el.setAiLowLight.value = String(cfg.lowLight);
    if (el.valAiLowLight) el.valAiLowLight.textContent = cfg.lowLight + "%";

    if (el.aiPresetButtons) {
      el.aiPresetButtons.forEach(function (btn) {
        var active = btn.getAttribute("data-ai-preset") === preset;
        btn.classList.toggle("is-active", active);
        btn.setAttribute("aria-pressed", active ? "true" : "false");
      });
    }

    if (el.hudAiBadge) el.hudAiBadge.hidden = !cfg.enabled;
    if (el.dockAiEnhance) {
      el.dockAiEnhance.classList.toggle("is-active", cfg.enabled);
      el.dockAiEnhance.setAttribute("aria-pressed", cfg.enabled ? "true" : "false");
    }
  }

  function applyFpsSettingsUI() {
    var unlocked = state.settings.fpsLimitUnlocked === true;
    var sdFps = Math.max(1, Math.min(30, Number(state.settings.sdMaxFps ?? 15)));
    var hdFps = Math.max(1, Math.min(30, Number(state.settings.hdMaxFps ?? 20)));
    var fhdFps = Math.max(1, Math.min(30, Number(state.settings.fhdMaxFps ?? 20)));

    if (el.setFpsUnlocker) el.setFpsUnlocker.checked = unlocked;
    if (el.fpsCapControls) el.fpsCapControls.classList.toggle("is-disabled", unlocked);
    if (el.setSdMaxFps) {
      el.setSdMaxFps.value = String(sdFps);
      el.setSdMaxFps.disabled = unlocked;
    }
    if (el.valSdMaxFps) el.valSdMaxFps.textContent = sdFps + " FPS";
    if (el.setHdMaxFps) {
      el.setHdMaxFps.value = String(hdFps);
      el.setHdMaxFps.disabled = unlocked;
    }
    if (el.valHdMaxFps) el.valHdMaxFps.textContent = hdFps + " FPS";
    if (el.setFhdMaxFps) {
      el.setFhdMaxFps.value = String(fhdFps);
      el.setFhdMaxFps.disabled = unlocked;
    }
    if (el.valFhdMaxFps) el.valFhdMaxFps.textContent = fhdFps + " FPS";
  }

  function resolveBroadcastProfile(presetKey) {
    var key = String(presetKey || "sd").toLowerCase();
    var unlocked = state.settings.fpsLimitUnlocked === true;
    if (key === "fhd") {
      return {
        preset: "fhd",
        width: 1920,
        height: 1080,
        fps: unlocked ? 30 : Math.max(1, Math.min(30, Number(state.settings.fhdMaxFps ?? 20))),
        quality: 0.72
      };
    }
    if (key === "hd") {
      return {
        preset: "hd",
        width: 1280,
        height: 720,
        fps: unlocked ? 30 : Math.max(1, Math.min(30, Number(state.settings.hdMaxFps ?? 20))),
        quality: 0.64
      };
    }
    return {
      preset: "sd",
      width: 854,
      height: 480,
      fps: unlocked ? 30 : Math.max(1, Math.min(30, Number(state.settings.sdMaxFps ?? 15))),
      quality: 0.50
    };
  }

  function applyPinnedBroadcasterSettings() {
    el.bPinLocalLock.checked = Boolean(state.settings.pinLocalSettings);
    if (state.settings.pinLocalSettings && state.settings.pinnedLocalPin) {
      el.bLanPin.value = state.settings.pinnedLocalPin;
    }

    el.bPinRemoteLock.checked = Boolean(state.settings.pinRemoteSettings);
    if (state.settings.pinRemoteSettings) {
      if (state.settings.pinnedRemotePin) {
        el.bRemotePin.value = state.settings.pinnedRemotePin;
      }
      if (state.settings.pinnedRemoteEndpoint) {
        var ep = state.settings.pinnedRemoteEndpoint;
        var colon = ep.lastIndexOf(":");
        if (colon > 0) {
          var savedPort = Number(ep.slice(colon + 1));
          if (savedPort >= 1024 && savedPort <= 65535) {
            el.bRemotePort.value = String(savedPort);
          }
        }
        el.bRemoteIp.textContent = ep;
      }
    }
  }

  function persistLocalPinIfLocked() {
    if (!el.bPinLocalLock.checked) return;
    saveSettings({
      pinLocalSettings: true,
      pinnedLocalPin: (el.bLanPin.value || "").trim()
    });
  }

  function persistRemotePinIfLocked() {
    if (!el.bPinRemoteLock.checked) return;
    var endpoint = (state.localIp ? (state.localIp + ":" + (el.bRemotePort.value || "41890")) : el.bRemoteIp.textContent);
    saveSettings({
      pinRemoteSettings: true,
      pinnedRemotePin: (el.bRemotePin.value || "").trim(),
      pinnedRemoteEndpoint: endpoint
    });
  }

  function updateTieneDiagaVisibility() {
    var unlocked = state.settings.tieneDiagaUnlocked === true;
    var showInBroadcast = unlocked && state.broadcastMode === "remote";
    el.tdPanelCard.hidden = !showInBroadcast;
    el.btnHideTdPanel.hidden = !unlocked;

    var paired = state.tieneDiaga.paired === true;
    el.tdStatusPill.textContent = paired ? "Eşleşti" : "Bağlı Değil";
    el.tdStatusPill.classList.toggle("is-paired", paired);
    el.tdUnpairedForm.hidden = paired;
    el.tdPairedInfo.hidden = !paired;
    if (paired) {
      el.tdPairedLabel.textContent = state.tieneDiaga.deviceLabel || "Panel bağlantısı aktif";
    }
  }

  async function refreshTieneDiagaStatus() {
    try {
      var res = await bridge.request("tienediaga.status", {});
      state.tieneDiaga.paired = Boolean(res && res.paired);
      state.tieneDiaga.deviceLabel = (res && res.deviceLabel)
        ? (res.deviceLabel + " — Panel bağlantısı aktif")
        : "Panel bağlantısı aktif";
    } catch (_) {
      state.tieneDiaga.paired = false;
    }
    updateTieneDiagaVisibility();
  }

  function navigate(target) {
    if (state.screen === "viewerSetup" && target !== "viewerSetup" &&
        !(target === "viewerLive" && state.viewerMode === "lan")) {
      bridge.send("lan.discoverStop", {});
    }

    state.screen = target;
    Object.keys(el.screens).forEach(function (key) {
      el.screens[key].hidden = key !== target;
    });

    if (target === "broadcastSetup") {
      applyPinnedBroadcasterSettings();
      setBroadcastMode(state.broadcastMode);
      refreshLocalIp();
      refreshMediaDevices();
    } else if (target === "viewerSetup") {
      setViewerMode(state.viewerMode);
    }
  }

  async function loadSettings() {
    try {
      var loaded = await bridge.request("settings.get", {});
      if (loaded && typeof loaded === "object") {
        state.settings = Object.assign({}, state.settings, loaded);
        state.settings.tieneDiagaUnlocked = loaded.tieneDiagaUnlocked === true;
      }
    } catch (_) {
      state.settings.tieneDiagaUnlocked = false;
    }

    el.setStartWindows.checked = Boolean(state.settings.startWithWindows);
    el.setMinimizeTray.checked = Boolean(state.settings.minimizeToTray);
    el.setHwAccel.checked = state.settings.hardwareAcceleration !== false;
    applyDeviceRole(state.settings.deviceRole);
    applyCustomBackground(state.settings.customBackgroundDataUrl);
    applyEnhancementUI();
    applyFpsSettingsUI();
    applyPinnedBroadcasterSettings();
    updateTieneDiagaVisibility();
  }

  async function saveSettings(patch) {
    state.settings = Object.assign({}, state.settings, patch || {});
    try {
      await bridge.request("settings.save", state.settings);
    } catch (err) {
      showToast(err.message || "Ayarlar kaydedilemedi.");
    }
    applyDeviceRole(state.settings.deviceRole);
    applyEnhancementUI();
    applyFpsSettingsUI();
    updateTieneDiagaVisibility();
  }

  async function refreshMediaDevices() {
    var devices = await media.enumerateDevices();
    populateSelect(el.cameraSelect, devices.cameras, "Varsayılan Kamera", "");
    populateSelect(el.setMicSelect, devices.microphones, "Sistem Varsayılanı", state.settings.micDeviceId);
    populateSelect(el.setSpeakerSelect, devices.speakers, "Sistem Varsayılanı", state.settings.speakerDeviceId);
  }

  function populateSelect(selectEl, items, defaultLabel, selectedValue) {
    if (!selectEl) return;
    selectEl.textContent = "";
    var defOpt = document.createElement("option");
    defOpt.value = "";
    defOpt.textContent = defaultLabel;
    selectEl.appendChild(defOpt);

    items.forEach(function (item) {
      var opt = document.createElement("option");
      opt.value = item.deviceId;
      opt.textContent = item.label;
      if (selectedValue && item.deviceId === selectedValue) {
        opt.selected = true;
      }
      selectEl.appendChild(opt);
    });
  }

  async function refreshLocalIp() {
    try {
      var res = await bridge.request("lan.getLocalIp", {});
      state.localIp = (res && res.ip) || "127.0.0.1";
      var remPort = el.bRemotePort.value || (res && res.port) || 41890;
      updateLocalBroadcastId(res && res.broadcastId);
      if (state.settings.pinRemoteSettings && state.settings.pinnedRemoteEndpoint) {
        el.bRemoteIp.textContent = state.settings.pinnedRemoteEndpoint;
      } else {
        el.bRemoteIp.textContent = state.localIp + ":" + remPort;
      }
    } catch (_) {
      if (!state.localBroadcastId) el.bLanIp.textContent = "Kimlik alınamadı";
      el.bRemoteIp.textContent = "IP alınamadı";
    }
  }

  function updateLocalBroadcastId(id) {
    if (!id) return;
    state.localBroadcastId = id;
    el.bLanIp.textContent = id;
    if (state.activeBroadcast && state.activeBroadcast.mode === "lan") {
      el.bcActiveEndpoint.textContent = "Kimlik " + id + " · Şifre " + state.activeBroadcast.pin;
    }
  }

  async function renewLocalBroadcastId() {
    el.btnRenewLanId.disabled = true;
    el.btnRenewActiveLanId.disabled = true;
    try {
      var result = await bridge.request("lan.renewBroadcastId", {});
      updateLocalBroadcastId(result.broadcastId);
    } catch (err) {
      showToast(err.message || "Yayın kimliği yenilenemedi.");
    } finally {
      el.btnRenewLanId.disabled = false;
      el.btnRenewActiveLanId.disabled = false;
    }
  }

  function generateRandomPin(inputEl) {
    inputEl.value = String(Math.floor(100000 + Math.random() * 900000));
  }

  // History Persistence & Rendering
  async function loadHistory(mode) {
    try {
      var res = await bridge.request("history.list", { mode: mode });
      var raw = Array.isArray(res)
        ? res
        : (res && (res.items || res.entries || res.history)) || [];
      state.history[mode] = raw.filter(function (item) {
        return !item.mode || item.mode === mode;
      });
    } catch (_) {
      state.history[mode] = [];
    }
    renderHistory(mode);
  }

  async function saveHistoryEntry(entry) {
    try {
      await bridge.request("history.save", entry);
      await loadHistory(entry.mode);
    } catch (_) {}
  }

  async function removeHistoryEntry(mode, id) {
    try {
      await bridge.request("history.remove", { id: id, mode: mode });
      await loadHistory(mode);
    } catch (err) {
      showToast(err.message || "Kayıt silinemedi.");
    }
  }

  async function clearHistory(mode) {
    try {
      await bridge.request("history.clear", { mode: mode });
      state.history[mode] = [];
      renderHistory(mode);
      showToast("Geçmiş temizlendi.");
    } catch (err) {
      showToast(err.message || "Geçmiş temizlenemedi.");
    }
  }

  function renderHistory(mode) {
    var container = mode === "lan"
      ? el.lanHistoryList
      : (mode === "remote" ? el.remoteHistoryList : el.btHistoryList);
    if (!container) return;

    var items = state.history[mode] || [];
    container.textContent = "";

    if (!items.length) {
      var empty = document.createElement("div");
      empty.className = "peer-empty";
      empty.textContent = mode === "bluetooth"
        ? "Henüz kayıtlı Bluetooth bağlantısı yok."
        : ("Henüz kayıtlı " + modeLabel(mode) + " bağlantısı yok.");
      container.appendChild(empty);
      return;
    }

    items.forEach(function (item) {
      var row = document.createElement("div");
      row.className = "history-row";

      var mainBtn = document.createElement("button");
      mainBtn.type = "button";
      mainBtn.className = "history-row-main";

      var title = document.createElement("span");
      title.className = "history-row-title" + (mode !== "bluetooth" ? " mono" : "");
      title.textContent = mode === "bluetooth"
        ? (item.label || item.name || item.address || "Bluetooth Cihazı")
        : (item.endpoint || item.label || "");

      var meta = document.createElement("span");
      meta.className = "history-row-meta";
      var subLabel = mode === "bluetooth"
        ? (item.address || "")
        : (item.label && item.label !== item.endpoint ? item.label : (item.pin ? "PIN kayıtlı" : ""));
      var timeText = formatHistoryTime(item.lastConnectedAt || item.updatedAt || item.timestamp);
      meta.textContent = [subLabel, timeText].filter(Boolean).join(" · ");

      mainBtn.appendChild(title);
      if (meta.textContent) mainBtn.appendChild(meta);

      function applyEntry() {
        if (mode === "lan") {
          el.vLanHost.value = item.endpoint || "";
          el.vLanPin.value = item.pin || "";
        } else if (mode === "remote") {
          el.vRemoteHost.value = item.endpoint || "";
          el.vRemotePin.value = item.pin || "";
        } else {
          state.vSelectedBtAddress = item.address || "";
          state.vSelectedBtName = item.label || item.name || "Bluetooth Cihazı";
          state.vSelectedBtDevice = { address: state.vSelectedBtAddress, name: state.vSelectedBtName };
          el.vBtName.textContent = state.vSelectedBtName + (state.vSelectedBtAddress ? " (" + state.vSelectedBtAddress + ")" : "");
        }
      }

      mainBtn.addEventListener("click", function () {
        applyEntry();
      });

      mainBtn.addEventListener("dblclick", function () {
        applyEntry();
        connectToStream();
      });

      var delBtn = document.createElement("button");
      delBtn.type = "button";
      delBtn.className = "history-del-btn";
      delBtn.title = "Geçmişten sil";
      delBtn.setAttribute("aria-label", "Geçmişten sil");
      delBtn.textContent = "×";
      delBtn.addEventListener("click", function (event) {
        event.stopPropagation();
        removeHistoryEntry(mode, item.id);
      });

      row.appendChild(mainBtn);
      row.appendChild(delBtn);
      container.appendChild(row);
    });
  }

  // Strict Broadcaster Mode Isolation
  function setBroadcastMode(mode) {
    state.broadcastMode = mode;
    el.bModeTabs.forEach(function (tab) {
      var active = tab.getAttribute("data-bmode") === mode;
      tab.classList.toggle("is-active", active);
      tab.setAttribute("aria-selected", active ? "true" : "false");
    });

    el.bPaneLan.hidden = mode !== "lan";
    el.bPaneRemote.hidden = mode !== "remote";
    el.bPaneBluetooth.hidden = mode !== "bluetooth";

    updateTieneDiagaVisibility();
    if (mode === "remote" && state.settings.tieneDiagaUnlocked === true) {
      refreshTieneDiagaStatus();
    }
    if (mode !== "bluetooth") {
      refreshLocalIp();
    }
  }

  // Strict Viewer Mode Isolation
  function setViewerMode(mode) {
    if (state.viewerMode === "lan" && mode !== "lan") {
      bridge.send("lan.discoverStop", {});
    }

    state.viewerMode = mode;
    el.vModeTabs.forEach(function (tab) {
      var active = tab.getAttribute("data-vmode") === mode;
      tab.classList.toggle("is-active", active);
      tab.setAttribute("aria-selected", active ? "true" : "false");
    });

    el.vPaneLan.hidden = mode !== "lan";
    el.vPaneRemote.hidden = mode !== "remote";
    el.vPaneBluetooth.hidden = mode !== "bluetooth";

    loadHistory(mode);

    if (mode === "lan") {
      startLanDiscovery();
    }
  }

  async function openBluetoothPairingSettings() {
    try {
      await bridge.request("bt.openPairingSettings", {});
      showToast("Windows Bluetooth eşleştirme ayarları açıldı.");
    } catch (err) {
      showToast(err.message || "Windows Bluetooth ayarları açılamadı.");
    }
  }

  function updateBroadcasterBtTargetUI() {
    if (state.selectedBtBroadcast) {
      var bName = state.selectedBtBroadcast.name || "Bluetooth Cihazı";
      var bAddr = state.selectedBtBroadcast.address || "";
      el.bBtTarget.textContent = bName + (bAddr ? " (" + bAddr + ")" : "");
      el.btnBBtClear.hidden = false;
    } else {
      el.bBtTarget.textContent = "Tüm eşli cihazlara açık";
      el.btnBBtClear.hidden = true;
    }
  }

  function closeBtPairedModal() {
    el.btPairedModal.hidden = true;
  }

  function closeBtNewDeviceModal() {
    el.btNewDeviceModal.hidden = true;
  }

  function openBtPairedModal(context) {
    state.btModalContext = context === "broadcast" ? "broadcast" : "viewer";
    el.btPairedSubtitle.textContent = state.btModalContext === "broadcast"
      ? "Yayın için hedef eşli cihaz seçin veya tüm eşli cihazlara açık bırakın."
      : "Bağlanmak istediğiniz eşli cihazı seçin, çift tıklayın veya Bağlan'a basın.";
    el.btPairedBroadcastFooter.hidden = state.btModalContext !== "broadcast";
    el.btPairedModal.hidden = false;
    loadBluetoothPairedModal();
  }

  async function loadBluetoothPairedModal() {
    var container = el.btPairedModalList;
    container.textContent = "";
    var loading = document.createElement("div");
    loading.className = "peer-empty";
    loading.textContent = "Eşleştirilmiş Bluetooth cihazları yükleniyor…";
    container.appendChild(loading);

    try {
      var res = await bridge.request("bt.listPaired", {});
      var list = (res && Array.isArray(res.devices)) ? res.devices : (Array.isArray(res) ? res : []);
      container.textContent = "";

      if (!list.length) {
        var empty = document.createElement("div");
        empty.className = "peer-empty";
        empty.textContent = "Eşleştirilmiş Bluetooth cihazı bulunamadı. '+ Yeni Cihaz Bağla' ile ekleyin.";
        container.appendChild(empty);
        return;
      }

      list.forEach(function (dev) {
        var addr = dev.address || dev.id || "";
        var name = dev.name || "Bluetooth Cihazı";

        var row = document.createElement("div");
        row.className = "bt-device-row";
        var isSelected = state.btModalContext === "broadcast"
          ? Boolean(state.selectedBtBroadcast && (state.selectedBtBroadcast.address || state.selectedBtBroadcast.id) === addr)
          : Boolean(state.vSelectedBtAddress && state.vSelectedBtAddress === addr);
        if (isSelected) row.classList.add("is-selected");

        var mainBtn = document.createElement("button");
        mainBtn.type = "button";
        mainBtn.className = "bt-device-main";
        var title = document.createElement("strong");
        title.textContent = name;
        var sub = document.createElement("span");
        sub.className = "peer-sub mono";
        sub.textContent = addr;
        mainBtn.appendChild(title);
        mainBtn.appendChild(sub);

        var actions = document.createElement("div");
        actions.className = "bt-device-actions";

        var pill = document.createElement("span");
        pill.className = "bt-pill" + (dev.connected ? " bt-pill-connected" : "");
        pill.textContent = dev.connected ? "Bağlı" : "Eşli";
        actions.appendChild(pill);

        function selectDevice() {
          if (state.btModalContext === "broadcast") {
            state.selectedBtBroadcast = dev;
            updateBroadcasterBtTargetUI();
            closeBtPairedModal();
            showToast("Hedef cihaz: " + name);
          } else {
            state.vSelectedBtAddress = addr;
            state.vSelectedBtName = name;
            state.vSelectedBtDevice = dev;
            el.vBtName.textContent = name + (addr ? " (" + addr + ")" : "");
            container.querySelectorAll(".bt-device-row").forEach(function (r) {
              r.classList.remove("is-selected");
            });
            row.classList.add("is-selected");
          }
        }

        mainBtn.addEventListener("click", selectDevice);

        if (state.btModalContext === "viewer") {
          mainBtn.addEventListener("dblclick", function () {
            selectDevice();
            closeBtPairedModal();
            connectToStream();
          });

          var connBtn = document.createElement("button");
          connBtn.type = "button";
          connBtn.className = "btn btn-green btn-xs";
          connBtn.textContent = "Bağlan";
          connBtn.addEventListener("click", function (event) {
            event.stopPropagation();
            selectDevice();
            closeBtPairedModal();
            connectToStream();
          });
          actions.appendChild(connBtn);
        }

        row.appendChild(mainBtn);
        row.appendChild(actions);
        container.appendChild(row);
      });
    } catch (err) {
      container.textContent = "";
      var errEl = document.createElement("div");
      errEl.className = "peer-empty";
      errEl.textContent = err.message || "Bluetooth listesi alınamadı.";
      container.appendChild(errEl);
    }
  }

  function openBtNewDeviceModal() {
    el.btNewDeviceModal.hidden = false;
    scanNearbyBluetoothDevices();
  }

  async function scanNearbyBluetoothDevices() {
    var container = el.btNearbyList;
    el.btScanBanner.hidden = false;
    el.btnBtScanRefresh.disabled = true;
    container.textContent = "";

    try {
      var res = await bridge.request("bt.scanNearby", {}, 20000);
      var list = (res && Array.isArray(res.devices)) ? res.devices : (Array.isArray(res) ? res : []);
      container.textContent = "";

      if (!list.length) {
        var empty = document.createElement("div");
        empty.className = "peer-empty";
        empty.textContent = "Yakında eşleştirilebilir Bluetooth cihazı bulunamadı. Telefonun Bluetooth görünürlüğünü açıp 'Tekrar Tara'ya basın veya Windows Bluetooth ayarlarını kullanın.";
        container.appendChild(empty);
        return;
      }

      list.forEach(function (dev) {
        var addr = dev.address || dev.id || "";
        var name = dev.name || "Bilinmeyen Cihaz";

        var row = document.createElement("div");
        row.className = "bt-device-row";

        var info = document.createElement("div");
        info.className = "bt-device-main";
        var title = document.createElement("strong");
        title.textContent = name;
        var sub = document.createElement("span");
        sub.className = "peer-sub mono";
        sub.textContent = addr;
        info.appendChild(title);
        info.appendChild(sub);

        var pairBtn = document.createElement("button");
        pairBtn.type = "button";
        pairBtn.className = "btn btn-primary btn-xs";
        pairBtn.textContent = dev.paired ? "Eşli" : "Eşleştir";
        pairBtn.disabled = Boolean(dev.paired);
        pairBtn.addEventListener("click", async function () {
          pairBtn.disabled = true;
          pairBtn.textContent = "Eşleştiriliyor…";
          try {
            await bridge.request("bt.pairDevice", { address: addr, name: name }, 25000);
            pairBtn.textContent = "Eşleşti";
            showToast(name + " eşleştirildi.");
          } catch (err) {
            pairBtn.disabled = false;
            pairBtn.textContent = "Eşleştir";
            showToast(err.message || "Eşleştirme başarısız.");
          }
        });

        row.appendChild(info);
        row.appendChild(pairBtn);
        container.appendChild(row);
      });
    } catch (err) {
      container.textContent = "";
      var errEl = document.createElement("div");
      errEl.className = "peer-empty";
      errEl.textContent = err.message || "Bluetooth taraması başarısız.";
      container.appendChild(errEl);
    } finally {
      el.btScanBanner.hidden = true;
      el.btnBtScanRefresh.disabled = false;
    }
  }

  function startLanDiscovery() {
    state.lanPeers.clear();
    renderLanPeers();
    bridge.send("lan.discoverStart", { port: 41890 });
  }

  function renderLanPeers() {
    el.vLanList.textContent = "";
    if (!state.lanPeers.size) {
      var empty = document.createElement("div");
      empty.className = "peer-empty";
      empty.textContent = "Yerel ağda yayıncı aranıyor…";
      el.vLanList.appendChild(empty);
      return;
    }

    state.lanPeers.forEach(function (peer) {
      var btn = document.createElement("button");
      btn.type = "button";
      btn.className = "peer-item";
      var endpoint = peer.ip + ":" + (peer.port || 41890);

      var left = document.createElement("div");
      var title = document.createElement("strong");
      title.textContent = peer.name || peer.hostName || "Owlwatch Yayıncı";
      var sub = document.createElement("span");
      sub.className = "peer-sub mono";
      sub.textContent = peer.broadcastId ? ("Kimlik " + peer.broadcastId) : endpoint;
      left.appendChild(title);
      left.appendChild(sub);

      var right = document.createElement("span");
      right.className = "peer-sub";
      right.textContent = "Seç";

      btn.appendChild(left);
      btn.appendChild(right);

      btn.addEventListener("click", function () {
        el.vLanHost.value = peer.broadcastId || endpoint;
        if (peer.pin) el.vLanPin.value = peer.pin;
        showToast(title.textContent + " seçildi.");
      });

      el.vLanList.appendChild(btn);
    });
  }

  async function openBroadcastCamera(session) {
    session.opening = true;
    try {
      var openingPreset = session.preset;
      var profile = resolveBroadcastProfile(openingPreset);
      session.cameraOpen = await media.startOffscreenCapture({
        deviceId: session.cameraId,
        width: profile.width,
        height: profile.height,
        fps: session.mode === "bluetooth" && state.settings.fpsLimitUnlocked !== true
          ? Math.min(profile.fps, 5) : profile.fps,
        quality: profile.quality,
        onFrame: function () {
          var now = performance.now();
          state.broadcastFrameTimes.push(now);
          while (state.broadcastFrameTimes.length && now - state.broadcastFrameTimes[0] > 2000) {
            state.broadcastFrameTimes.shift();
          }
          if (state.broadcastFrameTimes.length >= 2) {
            var span = (now - state.broadcastFrameTimes[0]) / 1000;
            if (span > 0) {
              el.bcActiveFps.textContent = ((state.broadcastFrameTimes.length - 1) / span).toFixed(1) + " FPS";
            }
          }
        }
      });
      if (session.cameraOpen && state.activeBroadcast === session && openingPreset !== session.preset) {
        media.setCaptureProfile(resolveBroadcastProfile(session.preset));
      }
    } finally {
      session.opening = false;
    }
  }

  function syncLocalCamera() {
    var session = state.activeBroadcast;
    if (!session || session.mode !== "lan") return;
    if (state.broadcastViewerCount === 0) {
      clearTimeout(session.retryTimer);
      session.retryTimer = null;
      if ((session.cameraOpen || session.opening) && !session.idleTimer) {
        session.idleTimer = setTimeout(function () {
          session.idleTimer = null;
          if (state.activeBroadcast !== session || state.broadcastViewerCount > 0) return;
          media.stopOffscreenCapture();
          session.cameraOpen = false;
          state.broadcastFrameTimes = [];
          el.bcActiveFps.textContent = "0 FPS";
        }, localCameraIdleMs);
      }
      return;
    }

    clearTimeout(session.idleTimer);
    session.idleTimer = null;
    if (session.cameraOpen || session.opening || session.retryTimer) return;
    openBroadcastCamera(session).then(function () {
      if (!session.cameraOpen && state.activeBroadcast === session) syncLocalCamera();
    }).catch(function (err) {
      if (state.activeBroadcast !== session || state.broadcastViewerCount === 0) return;
      if (!session.reportedCameraFailure) showToast(err.message || "Kamera açılamadı, yeniden deneniyor.");
      session.reportedCameraFailure = true;
      session.retryTimer = setTimeout(function () {
        session.retryTimer = null;
        syncLocalCamera();
      }, 2500);
    });
  }

  function changeBroadcastQuality(preset) {
    if (!state.activeBroadcast) return;
    state.activeBroadcast.preset = preset;
    media.setCaptureProfile(resolveBroadcastProfile(preset));
  }

  async function startBroadcast() {
    var mode = state.broadcastMode;
    var pin = (mode === "remote" ? el.bRemotePin.value : el.bLanPin.value).trim();
    if (mode !== "bluetooth" && !pin) {
      showToast("Lütfen yayın şifresini yazın veya 'Üret' ile oluşturun.");
      return;
    }

    var port = Number(mode === "remote" ? el.bRemotePort.value : el.bLanPort.value) || 41890;
    if (mode === "lan") persistLocalPinIfLocked();
    if (mode === "remote") persistRemotePinIfLocked();

    el.btnStartBroadcast.disabled = true;
    state.broadcastViewerCount = 0;
    state.broadcastFrameTimes = [];
    el.bcActiveFps.textContent = "0 FPS";
    try {
      var result = await bridge.request("broadcast.start", {
        mode: mode,
        pin: pin,
        port: port,
        endpoint: mode === "remote" ? el.bRemoteIp.textContent.trim() : "",
        bluetoothDevice: state.selectedBtBroadcast
      });
      var session = {
        mode: mode,
        pin: pin,
        cameraId: el.cameraSelect.value || "",
        preset: state.settings.defaultQuality || "sd"
      };
      state.activeBroadcast = session;
      el.bcActiveMode.textContent = modeLabel(mode);
      el.btnRenewActiveLanId.hidden = mode !== "lan";
      el.bcActiveViewers.textContent = String(state.broadcastViewerCount);
      if (mode === "lan") {
        updateLocalBroadcastId(result.broadcastId || state.localBroadcastId);
        syncLocalCamera();
      } else {
        el.bcActiveEndpoint.textContent = mode === "bluetooth"
          ? ((state.selectedBtBroadcast && state.selectedBtBroadcast.name) || "Tüm eşli cihazlara açık")
          : ((state.localIp || "LAN") + ":" + port + " · PIN " + pin);
        await openBroadcastCamera(session);
      }
      if (state.activeBroadcast === session) navigate("broadcastActive");
    } catch (err) {
      if (state.activeBroadcast) await endBroadcast();
      showToast(err.message || "Yayın başlatılamadı.");
    } finally {
      el.btnStartBroadcast.disabled = false;
    }
  }

  async function endBroadcast() {
    var session = state.activeBroadcast;
    state.activeBroadcast = null;
    if (session) {
      clearTimeout(session.idleTimer);
      clearTimeout(session.retryTimer);
    }
    media.stopOffscreenCapture();
    state.broadcastViewerCount = 0;
    try { await bridge.request("broadcast.stop", {}); } catch (_) {}
  }

  async function stopBroadcast() {
    await endBroadcast();
    navigate("broadcastSetup");
    showToast("Yayın durduruldu.");
  }

  // Viewer Connect / Disconnect & Frame Rendering
  async function connectToStream() {
    var payload = { mode: state.viewerMode };
    var historyEntry = null;

    if (state.viewerMode === "bluetooth") {
      if (!state.vSelectedBtAddress && !state.vSelectedBtName) {
        showToast("Lütfen eşleştirilmiş bir Bluetooth cihazı seçin.");
        return;
      }
      payload.bluetoothAddress = state.vSelectedBtAddress;
      payload.bluetoothName = state.vSelectedBtName;
      payload.bluetoothDevice = state.vSelectedBtDevice || {
        address: state.vSelectedBtAddress,
        name: state.vSelectedBtName
      };
      historyEntry = {
        id: "bt:" + (state.vSelectedBtAddress || state.vSelectedBtName),
        mode: "bluetooth",
        label: state.vSelectedBtName,
        name: state.vSelectedBtName,
        address: state.vSelectedBtAddress,
        lastConnectedAt: Date.now()
      };
    } else if (state.viewerMode === "lan") {
      var lanEndpoint = normalizeEndpoint(el.vLanHost.value);
      var lanPin = (el.vLanPin.value || "").trim();
      if (!lanEndpoint) {
        showToast("Lütfen 5 haneli yayın kimliğini girin veya bir yayıncı seçin.");
        return;
      }
      if (/^[0-9]{5}$/.test(lanEndpoint)) {
        payload.broadcastId = lanEndpoint;
      } else {
        payload.endpoint = lanEndpoint;
      }
      payload.pin = lanPin;
      historyEntry = {
        id: "lan:" + lanEndpoint,
        mode: "lan",
        endpoint: lanEndpoint,
        label: lanEndpoint,
        pin: lanPin,
        lastConnectedAt: Date.now()
      };
    } else {
      var remoteEndpoint = normalizeEndpoint(el.vRemoteHost.value);
      var remotePin = (el.vRemotePin.value || "").trim();
      if (!remoteEndpoint) {
        showToast("Lütfen hedef Uzak IP:Port adresini girin.");
        return;
      }
      payload.endpoint = remoteEndpoint;
      payload.ipPort = remoteEndpoint;
      payload.host = remoteEndpoint;
      payload.pin = remotePin;
      historyEntry = {
        id: "remote:" + remoteEndpoint,
        mode: "remote",
        endpoint: remoteEndpoint,
        label: remoteEndpoint,
        pin: remotePin,
        lastConnectedAt: Date.now()
      };
    }

    el.btnViewerConnectLan.disabled = true;
    el.btnViewerConnectRemote.disabled = true;
    el.btnViewerConnectBt.disabled = true;
    try {
      await bridge.request("viewer.connect", payload);
      if (historyEntry) {
        saveHistoryEntry(historyEntry);
      }

      state.viewerConnected = true;
      state.viewerRotation = 0;
      state.viewerFlashOn = false;
      state.viewerBtQuality = "SD";
      state.viewerFrameTimes = [];
      state.renderGen += 1;
      state.drawnGen = state.renderGen;

      el.dockRotateLabel.textContent = "0°";
      el.dockFlash.classList.remove("is-active");
      el.dockFlash.setAttribute("aria-pressed", "false");
      el.dockBtQualityLabel.textContent = "SD";
      el.dockBtQuality.classList.remove("is-active");
      el.dockBtQuality.hidden = false;

      el.hudModeLabel.textContent = modeLabel(state.viewerMode);
      el.hudFps.textContent = "0.0 FPS";
      el.hudRes.textContent = "--";
      el.hudBatteryVal.textContent = "--%";
      el.hudChargingIcon.hidden = true;
      el.viewerWaiting.hidden = false;
      el.viewerWaitingTitle.textContent = "Bağlanılıyor…";
      el.viewerWaitingSub.textContent = "İlk kamera karesi bekleniyor.";

      if (halfDuplex) halfDuplex.reset();
      navigate("viewerLive");
    } catch (err) {
      showToast(err.message || "Bağlantı kurulamadı.");
    } finally {
      el.btnViewerConnectLan.disabled = false;
      el.btnViewerConnectRemote.disabled = false;
      el.btnViewerConnectBt.disabled = false;
    }
  }

  async function disconnectViewer() {
    state.viewerConnected = false;
    state.renderGen += 1;
    state.drawnGen = state.renderGen;
    try {
      await bridge.request("viewer.disconnect", {});
    } catch (_) {}
    navigate("viewerSetup");
    showToast("İzleme bağlantısı sonlandırıldı.");
  }

  function base64ToBlob(b64, mime) {
    var clean = b64.indexOf(",") >= 0 ? b64.split(",")[1] : b64;
    var bin = atob(clean);
    var bytes = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i += 1) {
      bytes[i] = bin.charCodeAt(i);
    }
    return new Blob([bytes], { type: mime || "image/jpeg" });
  }

  function normalizeEndpoint(raw) {
    return String(raw || "")
      .trim()
      .replace(/^Owlwatch:\s*/i, "")
      .replace(/^https?:\/\//i, "")
      .replace(/\/+$/, "")
      .trim();
  }

  function ensureViewerEnhancer() {
    if (!viewerEnhancer && enhancerLib && el.viewerCanvas) {
      viewerEnhancer = enhancerLib.create(el.viewerCanvas);
      if (viewerEnhancer && typeof viewerEnhancer.getCanvas === "function") {
        el.viewerCanvas = viewerEnhancer.getCanvas();
      }
    }
    return viewerEnhancer;
  }

  function drawRaw2DFallback(bitmap) {
    if (!el.viewerCanvas) return;
    var ctx = null;
    try {
      ctx = el.viewerCanvas.getContext("2d");
    } catch (_) {
      ctx = null;
    }
    if (!ctx && el.viewerCanvas.parentNode) {
      var fresh = document.createElement("canvas");
      fresh.id = el.viewerCanvas.id || "viewer-canvas";
      fresh.className = el.viewerCanvas.className || "";
      fresh.width = bitmap.width || 1280;
      fresh.height = bitmap.height || 720;
      el.viewerCanvas.parentNode.replaceChild(fresh, el.viewerCanvas);
      el.viewerCanvas = fresh;
      ctx = fresh.getContext("2d");
    }
    if (!ctx) return;

    var rot = ((state.viewerRotation || 0) % 360 + 360) % 360;
    var rotated = rot === 90 || rot === 270;
    var targetW = rotated ? bitmap.height : bitmap.width;
    var targetH = rotated ? bitmap.width : bitmap.height;
    if (el.viewerCanvas.width !== targetW || el.viewerCanvas.height !== targetH) {
      el.viewerCanvas.width = targetW;
      el.viewerCanvas.height = targetH;
    }
    ctx.save();
    ctx.clearRect(0, 0, targetW, targetH);
    ctx.translate(targetW / 2, targetH / 2);
    ctx.rotate((rot * Math.PI) / 180);
    ctx.drawImage(bitmap, -bitmap.width / 2, -bitmap.height / 2);
    ctx.restore();
  }

  function drawViewerBitmap(bitmap) {
    var enh = ensureViewerEnhancer();
    if (!enh) {
      drawRaw2DFallback(bitmap);
      return;
    }
    enh.draw(bitmap, state.viewerRotation, getEnhancementConfig());
    if (typeof enh.getCanvas === "function") {
      el.viewerCanvas = enh.getCanvas();
    }
  }

  function loadImageElement(rawFrame) {
    return new Promise(function (resolve, reject) {
      var img = new Image();
      img.onload = function () {
        resolve(img);
      };
      img.onerror = function () {
        reject(new Error("JPEG kare yüklenemedi."));
      };
      img.src = rawFrame.indexOf("data:") === 0
        ? rawFrame
        : ("data:image/jpeg;base64," + rawFrame);
    });
  }

  function decodeFrameSource(rawFrame) {
    if (typeof createImageBitmap === "function") {
      try {
        var blob = base64ToBlob(rawFrame, "image/jpeg");
        return createImageBitmap(blob).catch(function () {
          return loadImageElement(rawFrame);
        });
      } catch (_) {
        return loadImageElement(rawFrame);
      }
    }
    return loadImageElement(rawFrame);
  }

  function handleIncomingViewerFrame(frame) {
    if (document.visibilityState === "hidden") return;
    var rawFrame = frame && (frame.jpegBase64 || frame.dataUrl);
    if (!state.viewerConnected || !rawFrame) return;

    ensureViewerEnhancer();
    state.renderGen += 1;
    var myGen = state.renderGen;

    decodeFrameSource(rawFrame).then(function (drawable) {
      try {
        if (!state.viewerConnected || myGen <= state.drawnGen) return;
        state.drawnGen = myGen;
        try {
          drawViewerBitmap(drawable);
        } catch (drawErr) {
          console.error("Owlwatch drawViewerBitmap fallback:", drawErr);
          drawRaw2DFallback(drawable);
        }
        el.viewerWaiting.hidden = true;

        var now = performance.now();
        state.viewerFrameTimes.push(now);
        while (state.viewerFrameTimes.length && now - state.viewerFrameTimes[0] > 2500) {
          state.viewerFrameTimes.shift();
        }
        if (typeof frame.fps === "number") {
          el.hudFps.textContent = frame.fps.toFixed(1) + " FPS";
        } else if (state.viewerFrameTimes.length >= 2) {
          var span = (state.viewerFrameTimes[state.viewerFrameTimes.length - 1] - state.viewerFrameTimes[0]) / 1000;
          if (span > 0) {
            el.hudFps.textContent = ((state.viewerFrameTimes.length - 1) / span).toFixed(1) + " FPS";
          }
        }

        var w = frame.width || drawable.naturalWidth || drawable.width || 0;
        var h = frame.height || drawable.naturalHeight || drawable.height || 0;
        if (w && h) {
          el.hudRes.textContent = w + "×" + h;
        }
        if (typeof frame.battery === "number" && frame.battery >= 0) {
          el.hudBatteryVal.textContent = Math.round(frame.battery) + "%";
        }
        if (typeof frame.charging === "boolean") {
          el.hudChargingIcon.hidden = !frame.charging;
        }
      } finally {
        if (drawable && typeof drawable.close === "function") drawable.close();
      }
    }).catch(function (err) {
      console.error("Owlwatch frame decode/render error:", err);
      if (state.viewerConnected && el.viewerWaiting && !el.viewerWaiting.hidden) {
        el.viewerWaitingSub.textContent = "Kare işlenemedi: " + ((err && err.message) || "bilinmeyen hata");
      }
    });
  }

  // Hidden 30-Tap + Master Password Unlock Logic
  function openMasterPasswordModal() {
    el.masterPwInput.value = "";
    el.masterPasswordModal.hidden = false;
    setTimeout(function () {
      el.masterPwInput.focus();
    }, 30);
  }

  function closeMasterPasswordModal() {
    el.masterPasswordModal.hidden = true;
    el.masterPwInput.value = "";
  }

  function handleAboutCardTap() {
    if (state.aboutTapTimer) clearTimeout(state.aboutTapTimer);
    state.aboutTapTimer = setTimeout(function () {
      state.aboutTapCount = 0;
    }, 2500);

    if (state.settings.tieneDiagaUnlocked === true) return;

    state.aboutTapCount += 1;

    if (state.aboutTapCount >= 25 && state.aboutTapCount <= 29) {
      var remaining = 30 - state.aboutTapCount;
      showToast("Gelişmiş panel bağlantısı için " + remaining + " dokunuş kaldı");
    } else if (state.aboutTapCount >= 30) {
      state.aboutTapCount = 0;
      clearTimeout(state.aboutTapTimer);
      openMasterPasswordModal();
    }
  }

  async function submitMasterPassword(event) {
    event.preventDefault();
    var password = el.masterPwInput.value || "";
    if (!password) {
      showToast("Hatalı master şifre.");
      return;
    }

    el.btnMasterPwSubmit.disabled = true;
    try {
      var res = await bridge.request("settings.verifyMasterPassword", { password: password });
      var matched = Boolean(res && (res.unlocked === true || res.valid === true || res.matched === true || res.ok === true));
      if (matched) {
        closeMasterPasswordModal();
        await saveSettings({ tieneDiagaUnlocked: true });
        showToast("TieneDiaga Panel Eşleştirme kilidi açıldı.");
      } else {
        showToast("Hatalı master şifre.");
        el.masterPwInput.value = "";
        el.masterPwInput.focus();
      }
    } catch (_) {
      showToast("Hatalı master şifre.");
    } finally {
      el.btnMasterPwSubmit.disabled = false;
    }
  }

  function bindEvents() {
    bridge.bindTitlebar({
      dragEl: el.titlebarDrag,
      minBtn: el.btnWinMin,
      maxBtn: el.btnWinMax,
      closeBtn: el.btnWinClose
    });

    el.btnRoleBroadcast.addEventListener("click", function () {
      navigate("broadcastSetup");
    });
    el.btnRoleViewer.addEventListener("click", function () {
      navigate("viewerSetup");
    });

    el.backButtons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        navigate(btn.getAttribute("data-nav") || "home");
      });
    });

    // Broadcaster setup controls
    el.bModeTabs.forEach(function (tab) {
      tab.addEventListener("click", function () {
        setBroadcastMode(tab.getAttribute("data-bmode"));
      });
    });
    el.btnGenLanPin.addEventListener("click", function () {
      generateRandomPin(el.bLanPin);
      persistLocalPinIfLocked();
    });
    el.btnGenRemotePin.addEventListener("click", function () {
      generateRandomPin(el.bRemotePin);
      persistRemotePinIfLocked();
    });
    el.bLanPin.addEventListener("change", persistLocalPinIfLocked);
    el.bRemotePin.addEventListener("change", persistRemotePinIfLocked);
    el.bLanPort.addEventListener("change", refreshLocalIp);
    el.bRemotePort.addEventListener("change", function () {
      refreshLocalIp();
      persistRemotePinIfLocked();
    });

    el.bPinLocalLock.addEventListener("change", function () {
      if (el.bPinLocalLock.checked) {
        saveSettings({
          pinLocalSettings: true,
          pinnedLocalPin: (el.bLanPin.value || "").trim()
        });
        showToast("Kapalı Devre şifresi sabitlendi.");
      } else {
        saveSettings({ pinLocalSettings: false, pinnedLocalPin: "" });
        showToast("Kapalı Devre şifre sabitlemesi kapatıldı.");
      }
    });

    el.bPinRemoteLock.addEventListener("change", function () {
      if (el.bPinRemoteLock.checked) {
        var ep = state.localIp ? (state.localIp + ":" + (el.bRemotePort.value || "41890")) : el.bRemoteIp.textContent;
        saveSettings({
          pinRemoteSettings: true,
          pinnedRemotePin: (el.bRemotePin.value || "").trim(),
          pinnedRemoteEndpoint: ep
        });
        showToast("Uzaktan İzleme IP ve şifresi sabitlendi.");
      } else {
        saveSettings({ pinRemoteSettings: false, pinnedRemotePin: "", pinnedRemoteEndpoint: "" });
        refreshLocalIp();
        showToast("Uzaktan İzleme sabitlemesi kapatıldı.");
      }
    });

    el.btnRenewLanId.addEventListener("click", renewLocalBroadcastId);
    el.btnRenewActiveLanId.addEventListener("click", renewLocalBroadcastId);
    el.btnCopyLan.addEventListener("click", function () {
      var text = el.bLanIp.textContent;
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(function () {
          showToast("Yerel ağ adresi kopyalandı.");
        }).catch(function () {
          showToast("Panoya kopyalanamadı.");
        });
      }
    });

    if (el.btnRefreshRemoteIp) {
      el.btnRefreshRemoteIp.addEventListener("click", async function () {
        el.btnRefreshRemoteIp.disabled = true;
        try {
          var currentPort = Number(el.bRemotePort.value) || 0;
          var res = await bridge.request("lan.refreshRemoteEndpoint", { currentPort: currentPort });
          if (res && res.endpoint) {
            state.localIp = res.ip || state.localIp;
            el.bRemotePort.value = String(res.port);
            el.bRemoteIp.textContent = res.endpoint;
            if (el.bPinRemoteLock && el.bPinRemoteLock.checked) {
              await saveSettings({
                pinRemoteSettings: true,
                pinnedRemotePin: (el.bRemotePin.value || "").trim(),
                pinnedRemoteEndpoint: res.endpoint
              });
            }
            showToast("Yeni uzak adres oluşturuldu: " + res.endpoint);
          }
        } catch (err) {
          showToast(err.message || "Uzak adres yenilenemedi.");
        } finally {
          el.btnRefreshRemoteIp.disabled = false;
        }
      });
    }

    el.btnShareRemoteIp.addEventListener("click", function () {
      var text = el.bRemoteIp.textContent + (el.bRemotePin.value ? (" (PIN: " + el.bRemotePin.value + ")") : "");
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(function () {
          showToast("Uzak IP:Port panoya kopyalandı.");
        }).catch(function () {
          showToast("Panoya kopyalanamadı.");
        });
      }
    });

    el.btnBOpenBtPaired.addEventListener("click", function () {
      openBtPairedModal("broadcast");
    });
    el.btnBOpenBtNew.addEventListener("click", openBtNewDeviceModal);
    el.btnBBtClear.addEventListener("click", function () {
      state.selectedBtBroadcast = null;
      updateBroadcasterBtTargetUI();
    });
    el.btnStartBroadcast.addEventListener("click", startBroadcast);
    el.btnStopBroadcast.addEventListener("click", stopBroadcast);

    // TieneDiaga Panel Eşleştirme actions
    el.btnTdClaim.addEventListener("click", async function () {
      var code = (el.tdPairCode.value || "").trim();
      if (code.length !== 6) {
        showToast("Lütfen 6 haneli panel eşleştirme kodunu girin.");
        return;
      }
      el.btnTdClaim.disabled = true;
      try {
        await bridge.request("tienediaga.pairClaim", { code: code });
        el.tdPairCode.value = "";
        showToast("TieneDiaga panel eşleştirmesi tamamlandı.");
        await refreshTieneDiagaStatus();
      } catch (err) {
        showToast(err.message || "Panel eşleştirme başarısız.");
      } finally {
        el.btnTdClaim.disabled = false;
      }
    });

    el.btnTdUnpair.addEventListener("click", async function () {
      el.btnTdUnpair.disabled = true;
      try {
        await bridge.request("tienediaga.unpair", {});
        showToast("TieneDiaga panel eşleşmesi kaldırıldı.");
        await refreshTieneDiagaStatus();
      } catch (err) {
        showToast(err.message || "Eşleşme kaldırılamadı.");
      } finally {
        el.btnTdUnpair.disabled = false;
      }
    });

    // Viewer setup & history controls
    el.vModeTabs.forEach(function (tab) {
      tab.addEventListener("click", function () {
        setViewerMode(tab.getAttribute("data-vmode"));
      });
    });
    el.btnVOpenBtPaired.addEventListener("click", function () {
      openBtPairedModal("viewer");
    });
    el.btnVOpenBtNew.addEventListener("click", openBtNewDeviceModal);

    // Bluetooth Modal 1 (#btPairedModal) events
    el.btnBtPairedRefresh.addEventListener("click", loadBluetoothPairedModal);
    el.btnBtPairedClose.addEventListener("click", closeBtPairedModal);
    el.btPairedModal.addEventListener("click", function (event) {
      if (event.target === el.btPairedModal) closeBtPairedModal();
    });
    el.btnBtPairedAny.addEventListener("click", function () {
      state.selectedBtBroadcast = null;
      updateBroadcasterBtTargetUI();
      closeBtPairedModal();
      showToast("Tüm eşli Bluetooth cihazlarına açık.");
    });

    // Bluetooth Modal 2 (#btNewDeviceModal) events
    el.btnBtScanRefresh.addEventListener("click", scanNearbyBluetoothDevices);
    el.btnBtNewClose.addEventListener("click", closeBtNewDeviceModal);
    el.btNewDeviceModal.addEventListener("click", function (event) {
      if (event.target === el.btNewDeviceModal) closeBtNewDeviceModal();
    });
    el.btnBtOsSettings.addEventListener("click", openBluetoothPairingSettings);
    el.btnPasteRemote.addEventListener("click", function () {
      if (navigator.clipboard && navigator.clipboard.readText) {
        navigator.clipboard.readText().then(function (txt) {
          var clean = (txt || "").trim();
          if (!clean) return;
          var match = clean.match(/([0-9a-zA-Z.:_-]+:\d{2,5})/);
          el.vRemoteHost.value = match ? match[1] : clean;
          var pinMatch = clean.match(/PIN[:\s]+(\d{4,8})/i);
          if (pinMatch) el.vRemotePin.value = pinMatch[1];
          showToast("Panodan yapıştırıldı.");
        }).catch(function () {
          showToast("Pano okunamadı.");
        });
      }
    });
    el.btnViewerConnectLan.addEventListener("click", connectToStream);
    el.btnViewerConnectRemote.addEventListener("click", connectToStream);
    el.btnViewerConnectBt.addEventListener("click", connectToStream);

    el.btnClearLanHistory.addEventListener("click", function () {
      clearHistory("lan");
    });
    el.btnClearRemoteHistory.addEventListener("click", function () {
      clearHistory("remote");
    });
    el.btnClearBtHistory.addEventListener("click", function () {
      clearHistory("bluetooth");
    });

    // Live viewer dock controls
    halfDuplex = media.createHalfDuplexAudio(function (audioState) {
      el.dockAudio.classList.toggle("is-active", audioState.audioEnabled);
      el.dockAudio.setAttribute("aria-pressed", audioState.audioEnabled ? "true" : "false");
      el.dockMic.classList.toggle("is-mic-on", audioState.micEnabled);
      el.dockMic.setAttribute("aria-pressed", audioState.micEnabled ? "true" : "false");
      el.micBanner.hidden = !audioState.micEnabled;

      bridge.send("viewer.command", {
        type: "audio",
        audioEnabled: audioState.audioEnabled,
        micEnabled: audioState.micEnabled
      });
    });

    el.dockAudio.addEventListener("click", function () {
      halfDuplex.toggleAudio();
    });

    el.dockMic.addEventListener("click", function () {
      halfDuplex.toggleMic();
    });

    el.dockFlash.addEventListener("click", function () {
      state.viewerFlashOn = !state.viewerFlashOn;
      el.dockFlash.classList.toggle("is-active", state.viewerFlashOn);
      el.dockFlash.setAttribute("aria-pressed", state.viewerFlashOn ? "true" : "false");
      bridge.send("viewer.command", { type: "flash", enabled: state.viewerFlashOn });
      showToast(state.viewerFlashOn ? "Flaş açıldı." : "Flaş kapatıldı.");
    });

    el.dockAiEnhance.addEventListener("click", function () {
      var next = !(state.settings.imageEnhancementEnabled !== false);
      saveSettings({ imageEnhancementEnabled: next, imageEnhancementAllQualities: true });
      showToast(next ? "Görüntü iyileştirme açıldı" : "Görüntü iyileştirme kapatıldı");
    });

    el.dockBtQuality.addEventListener("click", function () {
      state.viewerBtQuality = state.viewerBtQuality === "SD" ? "HD" : "SD";
      var isHd = state.viewerBtQuality === "HD";
      el.dockBtQualityLabel.textContent = state.viewerBtQuality;
      el.dockBtQuality.classList.toggle("is-active", isHd);
      bridge.send("viewer.command", { type: "quality", preset: isHd ? "hd" : "sd" });
      showToast(isHd ? "Yayın kalitesi: HD" : "Yayın kalitesi: SD (480p)");
    });

    el.dockRotate.addEventListener("click", function () {
      state.viewerRotation = (state.viewerRotation + 90) % 360;
      el.dockRotateLabel.textContent = state.viewerRotation + "°";
    });

    el.dockFullscreen.addEventListener("click", function () {
      if (!document.fullscreenElement) {
        if (el.viewerStage.requestFullscreen) {
          el.viewerStage.requestFullscreen().catch(function () {
            bridge.send("window.toggleMaximize", {});
          });
        } else {
          bridge.send("window.toggleMaximize", {});
        }
      } else if (document.exitFullscreen) {
        document.exitFullscreen().catch(function () {});
      }
    });

    el.dockDisconnect.addEventListener("click", disconnectViewer);

    // Settings Modal
    el.btnOpenSettings.addEventListener("click", function () {
      refreshMediaDevices();
      el.settingsModal.hidden = false;
    });
    el.btnCloseSettings.addEventListener("click", function () {
      el.settingsModal.hidden = true;
    });
    el.settingsModal.addEventListener("click", function (event) {
      if (event.target === el.settingsModal) {
        el.settingsModal.hidden = true;
      }
    });

    // Master Password Modal events
    el.masterPwForm.addEventListener("submit", submitMasterPassword);
    el.btnMasterPwClose.addEventListener("click", closeMasterPasswordModal);
    el.btnMasterPwCancel.addEventListener("click", closeMasterPasswordModal);
    el.masterPasswordModal.addEventListener("click", function (event) {
      if (event.target === el.masterPasswordModal) {
        closeMasterPasswordModal();
      }
    });

    document.addEventListener("keydown", function (event) {
      if (event.key !== "Escape") return;
      if (!el.masterPasswordModal.hidden) {
        closeMasterPasswordModal();
      } else if (!el.btNewDeviceModal.hidden) {
        closeBtNewDeviceModal();
      } else if (!el.btPairedModal.hidden) {
        closeBtPairedModal();
      } else if (!el.settingsModal.hidden) {
        el.settingsModal.hidden = true;
      }
    });

    // Device Role Segmented Control
    el.roleButtons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var role = btn.getAttribute("data-role") || "both";
        saveSettings({ deviceRole: role });
        showToast("Cihaz rolü güncellendi.");
      });
    });

    // Background Image Picker & Reset
    el.btnPickBg.addEventListener("click", async function () {
      el.btnPickBg.disabled = true;
      try {
        var res = await bridge.request("settings.pickBackground", {});
        if (res && !res.cancelled && res.customBackgroundDataUrl) {
          applyCustomBackground(res.customBackgroundDataUrl);
          showToast("Arka plan resmi güncellendi.");
        }
      } catch (err) {
        showToast(err.message || "Arka plan resmi seçilemedi.");
      } finally {
        el.btnPickBg.disabled = false;
      }
    });

    el.btnResetBg.addEventListener("click", async function () {
      el.btnResetBg.disabled = true;
      try {
        await bridge.request("settings.resetBackground", {});
        applyCustomBackground("");
        showToast("Arka plan varsayılana sıfırlandı.");
      } catch (err) {
        showToast(err.message || "Arka plan sıfırlanamadı.");
      } finally {
        el.btnResetBg.disabled = false;
      }
    });

    el.setStartWindows.addEventListener("change", function () {
      saveSettings({ startWithWindows: el.setStartWindows.checked });
    });
    el.setMinimizeTray.addEventListener("change", function () {
      saveSettings({ minimizeToTray: el.setMinimizeTray.checked });
    });
    el.setHwAccel.addEventListener("change", function () {
      saveSettings({ hardwareAcceleration: el.setHwAccel.checked });
    });

    // AI / GPU Image Enhancement settings
    el.setAiEnhance.addEventListener("change", function () {
      saveSettings({
        imageEnhancementEnabled: el.setAiEnhance.checked,
        imageEnhancementAllQualities: true
      });
    });

    el.aiPresetButtons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var key = btn.getAttribute("data-ai-preset") || "balanced";
        var p = AI_PRESETS[key] || AI_PRESETS.balanced;
        saveSettings({
          imageEnhancementEnabled: true,
          imageEnhancementPreset: key,
          imageEnhancementSharpness: p.sharpness,
          imageEnhancementDenoise: p.denoise,
          imageEnhancementLowLight: p.lowLight,
          imageEnhancementAllQualities: true
        });
      });
    });

    function handleAiSliderChange() {
      var sh = Number(el.setAiSharpness.value) || 0;
      var dn = Number(el.setAiDenoise.value) || 0;
      var ll = Number(el.setAiLowLight.value) || 0;
      el.valAiSharpness.textContent = sh + "%";
      el.valAiDenoise.textContent = dn + "%";
      el.valAiLowLight.textContent = ll + "%";
      saveSettings({
        imageEnhancementPreset: "custom",
        imageEnhancementSharpness: sh,
        imageEnhancementDenoise: dn,
        imageEnhancementLowLight: ll,
        imageEnhancementAllQualities: true
      });
    }

    el.setAiSharpness.addEventListener("input", handleAiSliderChange);
    el.setAiDenoise.addEventListener("input", handleAiSliderChange);
    el.setAiLowLight.addEventListener("input", handleAiSliderChange);

    // Stream Quality & FPS Caps
    el.setFpsUnlocker.addEventListener("change", function () {
      saveSettings({ fpsLimitUnlocked: el.setFpsUnlocker.checked });
      showToast(el.setFpsUnlocker.checked ? "FPS kısıtlaması kaldırıldı (30 FPS)" : "Özel FPS sınırları aktif");
    });

    function handleFpsSliderChange() {
      var sd = Number(el.setSdMaxFps.value) || 15;
      var hd = Number(el.setHdMaxFps.value) || 20;
      var fhd = Number(el.setFhdMaxFps.value) || 20;
      el.valSdMaxFps.textContent = sd + " FPS";
      el.valHdMaxFps.textContent = hd + " FPS";
      el.valFhdMaxFps.textContent = fhd + " FPS";
      saveSettings({ sdMaxFps: sd, hdMaxFps: hd, fhdMaxFps: fhd });
    }

    el.setSdMaxFps.addEventListener("input", handleFpsSliderChange);
    el.setHdMaxFps.addEventListener("input", handleFpsSliderChange);
    el.setFhdMaxFps.addEventListener("input", handleFpsSliderChange);
    el.setMicSelect.addEventListener("change", function () {
      saveSettings({ micDeviceId: el.setMicSelect.value });
    });
    el.setSpeakerSelect.addEventListener("change", function () {
      saveSettings({ speakerDeviceId: el.setSpeakerSelect.value });
    });

    // Hidden 30-tap About card & Hide button
    el.aboutVersionCard.addEventListener("click", handleAboutCardTap);
    el.aboutVersionCard.addEventListener("keydown", function (event) {
      if (event.key === "Enter" || event.key === " ") {
        event.preventDefault();
        handleAboutCardTap();
      }
    });

    el.btnHideTdPanel.addEventListener("click", function (event) {
      event.stopPropagation();
      state.aboutTapCount = 0;
      saveSettings({ tieneDiagaUnlocked: false });
      showToast("TieneDiaga panel bağlantısı gizlendi.");
    });

    // OTA Check & Download
    el.btnOtaCheck.addEventListener("click", async function () {
      el.btnOtaCheck.disabled = true;
      el.otaStatusText.textContent = "GitHub Releases kontrol ediliyor…";
      el.otaDownloadRow.hidden = true;
      state.pendingOtaRelease = null;
      try {
        var res = await bridge.request("ota.check", {});
        if (res && res.updateAvailable && res.downloadUrl) {
          state.pendingOtaRelease = res;
          el.otaStatusText.textContent = "Yeni sürüm bulundu (" + (res.assetName || "Owlwatch-Setup-x64.exe") + ").";
          el.otaLatestVer.textContent = "v" + (res.latestVersion || "1.5.1");
          el.otaDownloadRow.hidden = false;
        } else {
          el.otaStatusText.textContent = "Uygulamanız güncel (v" + ((res && res.currentVersion) || "1.7.8") + ").";
        }
      } catch (err) {
        el.otaStatusText.textContent = err.message || "Güncelleme denetimi başarısız.";
      } finally {
        el.btnOtaCheck.disabled = false;
      }
    });

    el.btnOtaDownload.addEventListener("click", async function () {
      if (!state.pendingOtaRelease || !state.pendingOtaRelease.downloadUrl) {
        showToast("Önce güncellemeleri denetleyin.");
        return;
      }
      el.btnOtaDownload.disabled = true;
      el.otaStatusText.textContent = "Kurulum paketi indiriliyor ve SHA-256 doğrulaması yapılıyor…";
      try {
        var rel = state.pendingOtaRelease;
        var res = await bridge.request("ota.downloadAndVerify", {
          downloadUrl: rel.downloadUrl,
          sha256: rel.sha256 || "",
          assetName: rel.assetName || "Owlwatch-Setup-x64.exe",
          launch: true
        });
        el.otaStatusText.textContent = (res && res.message) || "Güncelleme doğrulandı, kurulum başlatılıyor.";
        showToast("Güncelleme doğrulandı, kurulum başlatılıyor.");
      } catch (err) {
        el.otaStatusText.textContent = err.message || "Güncelleme doğrulanamadı.";
      } finally {
        el.btnOtaDownload.disabled = false;
      }
    });

    // Bridge Push Events
    bridge.on("viewer.frame", handleIncomingViewerFrame);

    bridge.on("lan.peerFound", function (peer) {
      if (!peer || !peer.ip || state.screen !== "viewerSetup" || state.viewerMode !== "lan") return;
      var key = peer.ip + ":" + (peer.port || 41890);
      state.lanPeers.set(key, peer);
      renderLanPeers();
    });

    bridge.on("broadcast.viewersChanged", function (info) {
      var count = typeof info === "number" ? info : (info && typeof info.count === "number" ? info.count : 0);
      state.broadcastViewerCount = count;
      el.bcActiveViewers.textContent = String(count);
      syncLocalCamera();
    });

    bridge.on("broadcast.command", function (cmd) {
      if (!cmd || !cmd.type) return;
      if (cmd.type === "disconnect") {
        stopBroadcast();
      } else if (cmd.type === "quality" && cmd.preset && media.setCaptureProfile) {
        changeBroadcastQuality(cmd.preset);
      }
    });

    bridge.on("broadcast.quality", function (info) {
      var preset = typeof info === "string" ? info : (info && (info.preset || info.quality));
      if (preset && media.setCaptureProfile) {
        changeBroadcastQuality(preset);
      }
    });

    bridge.on("window.stateChanged", function (info) {
      if (info && typeof info.maximized === "boolean") {
        el.btnWinMax.title = info.maximized ? "Önceki boyut" : "Ekranı kapla";
      }
    });

    bridge.on("viewer.error", function (info) {
      var msg = typeof info === "string" ? info : (info && (info.error || info.message));
      if (!msg) return;
      showToast(msg);
      if (el.viewerWaiting && !el.viewerWaiting.hidden && el.viewerWaitingSub) {
        el.viewerWaitingTitle.textContent = "Bağlantı Hatası";
        el.viewerWaitingSub.textContent = msg;
      }
    });

    bridge.on("app.toast", function (info) {
      var msg = typeof info === "string" ? info : (info && info.message);
      if (!msg) return;
      showToast(msg);
      if (state.viewerConnected && el.viewerWaiting && !el.viewerWaiting.hidden && el.viewerWaitingSub) {
        el.viewerWaitingSub.textContent = msg;
      }
    });
  }

  document.addEventListener("DOMContentLoaded", async function () {
    bindElements();
    ensureViewerEnhancer();
    bindEvents();
    await loadSettings();
    refreshMediaDevices();
    navigate("home");
  });
})();
