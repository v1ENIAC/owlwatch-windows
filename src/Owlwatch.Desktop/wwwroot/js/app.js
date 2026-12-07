"use strict";

(function () {
  var bridge = window.OwlBridge;
  var media = window.OwlMedia;

  var state = {
    screen: "home",
    broadcastMode: "lan",
    viewerMode: "lan",
    localIp: "",
    selectedBtBroadcast: null,
    vSelectedBtAddress: "",
    vSelectedBtName: "",
    vSelectedBtDevice: null,
    lanPeers: new Map(),
    broadcasting: false,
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
      tieneDiagaUnlocked: false
    },
    aboutTapCount: 0,
    aboutTapTimer: null,
    toastTimer: null,
    pendingOtaRelease: null
  };

  var el = {};
  var halfDuplex = null;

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
    el.bLanIp = document.getElementById("broadcast-lan-ip");
    el.btnCopyLan = document.getElementById("btn-copy-lan");
    el.bRemotePin = document.getElementById("broadcast-remote-pin");
    el.bRemotePort = document.getElementById("broadcast-remote-port");
    el.btnGenRemotePin = document.getElementById("btn-gen-remote-pin");
    el.bRemoteIp = document.getElementById("broadcast-remote-ip");
    el.btnShareRemoteIp = document.getElementById("btn-share-remote-ip");
    el.bBtList = document.getElementById("broadcast-bt-list");
    el.btnBtRefreshB = document.getElementById("btn-bt-refresh-b");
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
    el.btnStopBroadcast = document.getElementById("btn-stop-broadcast");

    // Viewer setup (strict mode panes)
    el.vModeTabs = Array.prototype.slice.call(document.querySelectorAll(".mode-tab[data-vmode]"));
    el.vPaneLan = document.getElementById("v-pane-lan");
    el.vPaneRemote = document.getElementById("v-pane-remote");
    el.vPaneBluetooth = document.getElementById("v-pane-bluetooth");
    el.vLanList = document.getElementById("viewer-lan-list");
    el.vLanHost = document.getElementById("viewer-lan-host");
    el.vLanPin = document.getElementById("viewer-lan-pin");
    el.btnViewerConnectLan = document.getElementById("btn-viewer-connect-lan");
    el.vRemoteHost = document.getElementById("viewer-remote-host");
    el.btnPasteRemote = document.getElementById("btn-paste-remote");
    el.vRemotePin = document.getElementById("viewer-remote-pin");
    el.btnViewerConnectRemote = document.getElementById("btn-viewer-connect-remote");
    el.vBtList = document.getElementById("viewer-bt-list");
    el.btnBtRefreshV = document.getElementById("btn-bt-refresh-v");
    el.vBtName = document.getElementById("viewer-bt-name");
    el.btnViewerConnectBt = document.getElementById("btn-viewer-connect-bt");

    // Live viewer
    el.viewerStage = document.getElementById("viewer-stage");
    el.viewerCanvas = document.getElementById("viewer-canvas");
    el.hudModeLabel = document.getElementById("hud-mode-label");
    el.hudFps = document.getElementById("hud-fps");
    el.hudRes = document.getElementById("hud-res");
    el.hudBatteryVal = document.getElementById("hud-battery-val");
    el.hudChargingIcon = document.getElementById("hud-charging-icon");
    el.micBanner = document.getElementById("mic-banner");
    el.viewerWaiting = document.getElementById("viewer-waiting");
    el.viewerWaitingTitle = document.getElementById("viewer-waiting-title");
    el.viewerWaitingSub = document.getElementById("viewer-waiting-sub");
    el.dockAudio = document.getElementById("dock-audio");
    el.dockMic = document.getElementById("dock-mic");
    el.dockFlash = document.getElementById("dock-flash");
    el.dockBtQuality = document.getElementById("dock-bt-quality");
    el.dockBtQualityLabel = document.getElementById("dock-bt-quality-label");
    el.dockRotate = document.getElementById("dock-rotate");
    el.dockRotateLabel = document.getElementById("dock-rotate-label");
    el.dockFullscreen = document.getElementById("dock-fullscreen");
    el.dockDisconnect = document.getElementById("dock-disconnect");

    // Settings modal
    el.settingsModal = document.getElementById("settings-modal");
    el.btnCloseSettings = document.getElementById("btn-close-settings");
    el.roleButtons = Array.prototype.slice.call(document.querySelectorAll(".seg-btn[data-role]"));
    el.bgStatusText = document.getElementById("bg-status-text");
    el.btnPickBg = document.getElementById("btn-pick-bg");
    el.btnResetBg = document.getElementById("btn-reset-bg");
    el.setMicSelect = document.getElementById("set-mic-select");
    el.setSpeakerSelect = document.getElementById("set-speaker-select");
    el.setStartWindows = document.getElementById("set-start-windows");
    el.setMinimizeTray = document.getElementById("set-minimize-tray");
    el.setHwAccel = document.getElementById("set-hw-accel");
    el.aboutAppCard = document.getElementById("about-app-card");
    el.btnHideTdPanel = document.getElementById("btn-hide-td-panel");
    el.otaStatusText = document.getElementById("ota-status-text");
    el.btnOtaCheck = document.getElementById("btn-ota-check");
    el.otaDownloadRow = document.getElementById("ota-download-row");
    el.otaLatestVer = document.getElementById("ota-latest-ver");
    el.btnOtaDownload = document.getElementById("btn-ota-download");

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
      el.tdPairedLabel.textContent = (state.tieneDiaga.deviceLabel || "Panel bağlantısı aktif");
    }
  }

  async function refreshTieneDiagaStatus() {
    try {
      var res = await bridge.request("tienediaga.status", {});
      state.tieneDiaga.paired = Boolean(res && res.paired);
      state.tieneDiaga.deviceLabel = (res && res.deviceLabel) ? (res.deviceLabel + " — Panel bağlantısı aktif") : "Panel bağlantısı aktif";
    } catch (_) {
      state.tieneDiaga.paired = false;
    }
    updateTieneDiagaVisibility();
  }

  function navigate(target) {
    if (state.screen === "viewerSetup" && target !== "viewerSetup") {
      bridge.send("lan.discoverStop", {});
    }

    state.screen = target;
    Object.keys(el.screens).forEach(function (key) {
      el.screens[key].hidden = key !== target;
    });

    if (target === "broadcastSetup") {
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
        // Never auto-unlock unless explicitly persisted true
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
      var lanPort = el.bLanPort.value || (res && res.port) || 41890;
      var remPort = el.bRemotePort.value || (res && res.port) || 41890;
      el.bLanIp.textContent = state.localIp + ":" + lanPort;
      el.bRemoteIp.textContent = state.localIp + ":" + remPort;
    } catch (_) {
      el.bLanIp.textContent = "IP alınamadı";
      el.bRemoteIp.textContent = "IP alınamadı";
    }
  }

  function generateRandomPin(inputEl) {
    inputEl.value = String(Math.floor(100000 + Math.random() * 900000));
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
    if (mode === "bluetooth") {
      loadBluetoothPaired("broadcast");
    } else {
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

    if (mode === "lan") {
      startLanDiscovery();
    } else if (mode === "bluetooth") {
      loadBluetoothPaired("viewer");
    }
  }

  async function loadBluetoothPaired(target) {
    var container = target === "broadcast" ? el.bBtList : el.vBtList;
    container.textContent = "";
    var loading = document.createElement("div");
    loading.className = "peer-empty";
    loading.textContent = "Eşleştirilmiş Bluetooth cihazları taranıyor…";
    container.appendChild(loading);

    try {
      var res = await bridge.request("bt.listPaired", {});
      var list = (res && Array.isArray(res.devices)) ? res.devices : (Array.isArray(res) ? res : []);
      container.textContent = "";

      if (!list.length) {
        var empty = document.createElement("div");
        empty.className = "peer-empty";
        empty.textContent = "Eşleştirilmiş Bluetooth cihazı bulunamadı.";
        container.appendChild(empty);
        return;
      }

      list.forEach(function (dev) {
        var btn = document.createElement("button");
        btn.type = "button";
        btn.className = "peer-item";
        var addr = dev.address || dev.id || "";
        var name = dev.name || "Bluetooth Cihazı";

        if (target === "viewer" && state.vSelectedBtAddress && state.vSelectedBtAddress === addr) {
          btn.classList.add("is-selected");
        }

        var left = document.createElement("div");
        var title = document.createElement("strong");
        title.textContent = name;
        var sub = document.createElement("span");
        sub.className = "peer-sub mono";
        sub.textContent = addr;
        left.appendChild(title);
        left.appendChild(sub);

        var badge = document.createElement("span");
        badge.className = "peer-sub";
        badge.textContent = dev.connected ? "Bağlı" : "Eşli";

        btn.appendChild(left);
        btn.appendChild(badge);

        function selectBtItem() {
          var siblings = container.querySelectorAll(".peer-item");
          siblings.forEach(function (s) { s.classList.remove("is-selected"); });
          btn.classList.add("is-selected");

          if (target === "broadcast") {
            state.selectedBtBroadcast = dev;
          } else {
            // ONLY update Bluetooth state — NEVER touch Remote IP:Port input!
            state.vSelectedBtAddress = addr;
            state.vSelectedBtName = name;
            state.vSelectedBtDevice = dev;
            el.vBtName.textContent = name + (addr ? " (" + addr + ")" : "");
          }
        }

        btn.addEventListener("click", selectBtItem);
        if (target === "viewer") {
          btn.addEventListener("dblclick", function () {
            selectBtItem();
            connectToStream();
          });
        }

        container.appendChild(btn);
      });
    } catch (err) {
      container.textContent = "";
      var errEl = document.createElement("div");
      errEl.className = "peer-empty";
      errEl.textContent = err.message || "Bluetooth listesi alınamadı.";
      container.appendChild(errEl);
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
      empty.textContent = "UDP 41890 üzerinde yayıncı cihaz aranıyor…";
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
      sub.textContent = endpoint;
      left.appendChild(title);
      left.appendChild(sub);

      var right = document.createElement("span");
      right.className = "peer-sub";
      right.textContent = "Seç";

      btn.appendChild(left);
      btn.appendChild(right);

      btn.addEventListener("click", function () {
        el.vLanHost.value = endpoint;
        if (peer.pin) el.vLanPin.value = peer.pin;
        showToast(title.textContent + " seçildi.");
      });

      el.vLanList.appendChild(btn);
    });
  }

  // Broadcaster Start / Stop
  async function startBroadcast() {
    if (state.broadcastMode === "bluetooth" && !state.selectedBtBroadcast) {
      showToast("Lütfen eşleştirilmiş bir Bluetooth cihazı seçin.");
      return;
    }

    var pin = state.broadcastMode === "remote"
      ? ((el.bRemotePin.value || "").trim() || "482910")
      : ((el.bLanPin.value || "").trim() || "482910");
    var port = state.broadcastMode === "remote"
      ? (Number(el.bRemotePort.value) || 41890)
      : (Number(el.bLanPort.value) || 41890);
    var cameraId = el.cameraSelect.value || "";

    el.btnStartBroadcast.disabled = true;
    try {
      await bridge.request("broadcast.start", {
        mode: state.broadcastMode,
        pin: pin,
        port: port,
        bluetoothDevice: state.selectedBtBroadcast
      });

      state.broadcastFrameTimes = [];
      await media.startOffscreenCapture({
        deviceId: cameraId,
        fps: state.broadcastMode === "bluetooth" ? 5 : 18,
        quality: state.broadcastMode === "bluetooth" ? 0.52 : 0.68,
        onFrame: function () {
          var now = performance.now();
          state.broadcastFrameTimes.push(now);
          while (state.broadcastFrameTimes.length && now - state.broadcastFrameTimes[0] > 2000) {
            state.broadcastFrameTimes.shift();
          }
          if (state.broadcastFrameTimes.length >= 2) {
            var span = (state.broadcastFrameTimes[state.broadcastFrameTimes.length - 1] - state.broadcastFrameTimes[0]) / 1000;
            if (span > 0) {
              el.bcActiveFps.textContent = ((state.broadcastFrameTimes.length - 1) / span).toFixed(1) + " FPS";
            }
          }
        }
      });

      state.broadcasting = true;
      el.bcActiveMode.textContent = modeLabel(state.broadcastMode);
      el.bcActiveEndpoint.textContent = state.broadcastMode === "bluetooth"
        ? (state.selectedBtBroadcast.name || "Bluetooth")
        : ((state.localIp || "LAN") + ":" + port + " · PIN " + pin);
      el.bcActiveViewers.textContent = "0";
      navigate("broadcastActive");
    } catch (err) {
      media.stopOffscreenCapture();
      showToast(err.message || "Yayın başlatılamadı.");
    } finally {
      el.btnStartBroadcast.disabled = false;
    }
  }

  async function stopBroadcast() {
    media.stopOffscreenCapture();
    state.broadcasting = false;
    try {
      await bridge.request("broadcast.stop", {});
    } catch (_) {}
    navigate("broadcastSetup");
    showToast("Yayın durduruldu.");
  }

  // Viewer Connect / Disconnect & Frame Rendering
  async function connectToStream() {
    var payload = { mode: state.viewerMode };

    if (state.viewerMode === "bluetooth") {
      if (!state.vSelectedBtAddress && !state.vSelectedBtName) {
        showToast("Lütfen eşleştirilmiş bir Bluetooth cihazı seçin.");
        return;
      }
      payload.btAddress = state.vSelectedBtAddress;
      payload.btName = state.vSelectedBtName;
      payload.bluetoothAddress = state.vSelectedBtAddress;
      payload.bluetoothName = state.vSelectedBtName;
      payload.bluetoothDevice = state.vSelectedBtDevice || {
        address: state.vSelectedBtAddress,
        name: state.vSelectedBtName
      };
    } else if (state.viewerMode === "lan") {
      var lanEndpoint = (el.vLanHost.value || "").trim();
      var lanPin = (el.vLanPin.value || "").trim();
      if (!lanEndpoint) {
        showToast("Lütfen yerel ağdaki bir yayıncıyı seçin veya IP:Port girin.");
        return;
      }
      payload.endpoint = lanEndpoint;
      payload.ipPort = lanEndpoint;
      payload.host = lanEndpoint;
      payload.pin = lanPin;
    } else {
      // Remote mode: always read directly from DOM input .value.trim()
      var remoteEndpoint = (el.vRemoteHost.value || "").trim();
      var remotePin = (el.vRemotePin.value || "").trim();
      if (!remoteEndpoint) {
        showToast("Lütfen hedef Uzak IP:Port adresini girin.");
        return;
      }
      payload.endpoint = remoteEndpoint;
      payload.ipPort = remoteEndpoint;
      payload.host = remoteEndpoint;
      payload.pin = remotePin;
    }

    el.btnViewerConnectLan.disabled = true;
    el.btnViewerConnectRemote.disabled = true;
    el.btnViewerConnectBt.disabled = true;
    try {
      await bridge.request("viewer.connect", payload);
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
      el.dockBtQuality.hidden = state.viewerMode !== "bluetooth";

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

  function drawViewerBitmap(bitmap) {
    var ctx = el.viewerCanvas.getContext("2d");
    if (!ctx) return;

    var rotated = state.viewerRotation === 90 || state.viewerRotation === 270;
    var targetW = rotated ? bitmap.height : bitmap.width;
    var targetH = rotated ? bitmap.width : bitmap.height;

    if (el.viewerCanvas.width !== targetW || el.viewerCanvas.height !== targetH) {
      el.viewerCanvas.width = targetW;
      el.viewerCanvas.height = targetH;
    }

    ctx.save();
    ctx.clearRect(0, 0, targetW, targetH);
    ctx.translate(targetW / 2, targetH / 2);
    ctx.rotate((state.viewerRotation * Math.PI) / 180);
    ctx.drawImage(bitmap, -bitmap.width / 2, -bitmap.height / 2);
    ctx.restore();
  }

  function handleIncomingViewerFrame(frame) {
    var rawFrame = frame && (frame.jpegBase64 || frame.dataUrl);
    if (!state.viewerConnected || !rawFrame) return;
    if (typeof createImageBitmap !== "function") return;

    state.renderGen += 1;
    var myGen = state.renderGen;
    var blob = base64ToBlob(rawFrame, "image/jpeg");

    createImageBitmap(blob).then(function (bitmap) {
      try {
        if (!state.viewerConnected || myGen <= state.drawnGen) return;
        state.drawnGen = myGen;
        drawViewerBitmap(bitmap);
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

        el.hudRes.textContent = (frame.width || bitmap.width) + "×" + (frame.height || bitmap.height);
        if (typeof frame.battery === "number" && frame.battery >= 0) {
          el.hudBatteryVal.textContent = Math.round(frame.battery) + "%";
        }
        if (typeof frame.charging === "boolean") {
          el.hudChargingIcon.hidden = !frame.charging;
        }
      } finally {
        if (typeof bitmap.close === "function") bitmap.close();
      }
    }).catch(function () {});
  }

  // Hidden 20-Tap Unlock Logic
  function handleAboutCardTap() {
    if (state.aboutTapTimer) clearTimeout(state.aboutTapTimer);
    state.aboutTapTimer = setTimeout(function () {
      state.aboutTapCount = 0;
    }, 3000);

    if (state.settings.tieneDiagaUnlocked === true) return;

    state.aboutTapCount += 1;

    if (state.aboutTapCount >= 15 && state.aboutTapCount <= 19) {
      var remaining = 20 - state.aboutTapCount;
      showToast("Gelişmiş panel bağlantısı için " + remaining + " dokunuş kaldı");
    } else if (state.aboutTapCount >= 20) {
      state.aboutTapCount = 0;
      clearTimeout(state.aboutTapTimer);
      saveSettings({ tieneDiagaUnlocked: true });
      showToast("TieneDiaga Panel Eşleştirme kilidi açıldı.");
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
    });
    el.btnGenRemotePin.addEventListener("click", function () {
      generateRandomPin(el.bRemotePin);
    });
    el.bLanPort.addEventListener("change", refreshLocalIp);
    el.bRemotePort.addEventListener("change", refreshLocalIp);

    el.btnCopyLan.addEventListener("click", function () {
      var text = el.bLanIp.textContent + " (PIN: " + el.bLanPin.value + ")";
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(function () {
          showToast("Yerel ağ adresi ve PIN kopyalandı.");
        }).catch(function () {
          showToast("Panoya kopyalanamadı.");
        });
      }
    });

    el.btnShareRemoteIp.addEventListener("click", function () {
      var text = el.bRemoteIp.textContent + " (PIN: " + el.bRemotePin.value + ")";
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(function () {
          showToast("Uzak IP:Port ve PIN panoya kopyalandı.");
        }).catch(function () {
          showToast("Panoya kopyalanamadı.");
        });
      }
    });

    el.btnBtRefreshB.addEventListener("click", function () {
      loadBluetoothPaired("broadcast");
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

    // Viewer setup controls
    el.vModeTabs.forEach(function (tab) {
      tab.addEventListener("click", function () {
        setViewerMode(tab.getAttribute("data-vmode"));
      });
    });
    el.btnBtRefreshV.addEventListener("click", function () {
      loadBluetoothPaired("viewer");
    });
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

    el.dockBtQuality.addEventListener("click", function () {
      if (state.viewerMode !== "bluetooth") return;
      state.viewerBtQuality = state.viewerBtQuality === "SD" ? "HD" : "SD";
      el.dockBtQualityLabel.textContent = state.viewerBtQuality;
      bridge.send("viewer.command", { type: "quality", preset: state.viewerBtQuality });
      showToast("Bluetooth kalitesi " + state.viewerBtQuality + " olarak ayarlandı.");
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
    document.addEventListener("keydown", function (event) {
      if (event.key === "Escape" && !el.settingsModal.hidden) {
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
    el.setMicSelect.addEventListener("change", function () {
      saveSettings({ micDeviceId: el.setMicSelect.value });
    });
    el.setSpeakerSelect.addEventListener("change", function () {
      saveSettings({ speakerDeviceId: el.setSpeakerSelect.value });
    });

    // Hidden 20-tap About card & Hide button
    el.aboutAppCard.addEventListener("click", handleAboutCardTap);
    el.aboutAppCard.addEventListener("keydown", function (event) {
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
          el.otaLatestVer.textContent = "v" + (res.latestVersion || "1.3.1");
          el.otaDownloadRow.hidden = false;
        } else {
          el.otaStatusText.textContent = "Uygulamanız güncel (v" + ((res && res.currentVersion) || "1.3.0") + ").";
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
        el.otaStatusText.textContent = (res && res.message) || "Güncelleme doğrulandı ve kurulum sihirbazı başlatıldı.";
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
      if (!peer || !peer.ip) return;
      state.lanPeers.set(peer.ip + ":" + (peer.port || 41890), peer);
      renderLanPeers();
    });

    bridge.on("broadcast.viewersChanged", function (info) {
      var count = typeof info === "number" ? info : (info && typeof info.count === "number" ? info.count : 0);
      el.bcActiveViewers.textContent = String(count);
    });

    bridge.on("broadcast.command", function (cmd) {
      if (!cmd || !cmd.type) return;
      if (cmd.type === "disconnect") {
        stopBroadcast();
      }
    });

    bridge.on("window.stateChanged", function (info) {
      if (info && typeof info.maximized === "boolean") {
        el.btnWinMax.title = info.maximized ? "Önceki boyut" : "Ekranı kapla";
      }
    });

    bridge.on("app.toast", function (info) {
      var msg = typeof info === "string" ? info : (info && info.message);
      if (msg) showToast(msg);
    });
  }

  document.addEventListener("DOMContentLoaded", async function () {
    bindElements();
    bindEvents();
    await loadSettings();
    refreshMediaDevices();
    navigate("home");
  });
})();
