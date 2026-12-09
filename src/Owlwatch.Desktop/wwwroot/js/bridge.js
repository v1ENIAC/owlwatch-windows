"use strict";

(function (global) {
  var MASTER_PW_SHA256 = "63b0605b31cfec97ac7eb1526025fad8db81183549ac0d79a36cfdda88a6e3b2";
  var HISTORY_STORAGE_KEY = "owlwatch_v140_history";

  var hasNativeBridge = Boolean(
    global.chrome &&
    global.chrome.webview &&
    typeof global.chrome.webview.postMessage === "function"
  );

  var reqCounter = 0;
  var pending = new Map();
  var listeners = new Map();

  // Safe local browser-preview fallback state (used only when WebView2 host is absent)
  var mockSettings = {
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
  };
  var mockTdPaired = false;
  var mockBroadcastId = "12345";

  function loadLocalHistory() {
    try {
      var raw = global.localStorage.getItem(HISTORY_STORAGE_KEY);
      var parsed = raw ? JSON.parse(raw) : [];
      return Array.isArray(parsed) ? parsed : [];
    } catch (_) {
      return [];
    }
  }

  function saveLocalHistory(items) {
    try {
      global.localStorage.setItem(HISTORY_STORAGE_KEY, JSON.stringify(items));
    } catch (_) {}
  }

  async function sha256Hex(text) {
    if (!global.crypto || !global.crypto.subtle) return "";
    var data = new TextEncoder().encode(String(text || ""));
    var hashBuf = await global.crypto.subtle.digest("SHA-256", data);
    var bytes = new Uint8Array(hashBuf);
    var hex = "";
    for (var i = 0; i < bytes.length; i += 1) {
      hex += bytes[i].toString(16).padStart(2, "0");
    }
    return hex;
  }

  function emit(eventType, payload) {
    var set = listeners.get(eventType);
    if (!set) return;
    set.forEach(function (fn) {
      try {
        fn(payload);
      } catch (_) {}
    });
  }

  function handleHostMessage(raw) {
    var msg = raw;
    if (typeof raw === "string") {
      try {
        msg = JSON.parse(raw);
      } catch (_) {
        return;
      }
    }
    if (!msg || typeof msg !== "object") return;

    if (msg.type === "response" && msg.requestId) {
      var entry = pending.get(msg.requestId);
      if (!entry) return;
      pending.delete(msg.requestId);
      clearTimeout(entry.timer);
      if (msg.ok) {
        entry.resolve(msg.data !== undefined ? msg.data : {});
      } else {
        entry.reject(new Error(msg.error || "İstek başarısız."));
      }
      return;
    }

    if (msg.type) {
      emit(msg.type, msg.payload !== undefined ? msg.payload : msg.data);
    }
  }

  if (hasNativeBridge && typeof global.chrome.webview.addEventListener === "function") {
    global.chrome.webview.addEventListener("message", function (event) {
      handleHostMessage(event.data);
    });
  }

  async function mockResponse(type, payload) {
    var p = payload || {};
    switch (type) {
      case "settings.get":
        return Object.assign({}, mockSettings);
      case "settings.save":
        mockSettings = Object.assign({}, mockSettings, p);
        return Object.assign({}, mockSettings);
      case "settings.pickBackground":
        return { cancelled: true, customBackgroundDataUrl: mockSettings.customBackgroundDataUrl };
      case "settings.resetBackground":
        mockSettings.customBackgroundDataUrl = "";
        return { customBackgroundDataUrl: "" };
      case "settings.verifyMasterPassword": {
        var digest = await sha256Hex(p.password || "");
        var matched = digest === MASTER_PW_SHA256;
        if (matched) mockSettings.tieneDiagaUnlocked = true;
        return { valid: matched, ok: matched };
      }
      case "history.list": {
        var all = loadLocalHistory();
        var filtered = p.mode ? all.filter(function (item) { return item.mode === p.mode; }) : all;
        return { items: filtered };
      }
      case "history.save": {
        var list = loadLocalHistory();
        var id = p.id || (p.mode + ":" + (p.endpoint || p.address || Date.now()));
        var next = list.filter(function (item) { return item.id !== id; });
        next.unshift(Object.assign({}, p, { id: id, lastConnectedAt: p.lastConnectedAt || Date.now() }));
        if (next.length > 50) next = next.slice(0, 50);
        saveLocalHistory(next);
        return { ok: true, id: id };
      }
      case "history.remove": {
        var rem = loadLocalHistory().filter(function (item) { return item.id !== p.id; });
        saveLocalHistory(rem);
        return { ok: true };
      }
      case "history.clear": {
        var kept = p.mode ? loadLocalHistory().filter(function (item) { return item.mode !== p.mode; }) : [];
        saveLocalHistory(kept);
        return { ok: true };
      }
      case "lan.getLocalIp":
        return { ip: "127.0.0.1", port: 41890, broadcastId: mockBroadcastId };
      case "lan.renewBroadcastId":
        mockBroadcastId = String(Number(mockBroadcastId) === 99999 ? 10000 : Number(mockBroadcastId) + 1);
        return { broadcastId: mockBroadcastId };
      case "broadcast.start":
        return { broadcasting: true, broadcastId: p.mode === "lan" ? mockBroadcastId : null };
      case "bt.listPaired":
        return { devices: [] };
      case "bt.openPairingSettings":
        return { opened: true };
      case "bt.scanNearby":
        return { devices: [] };
      case "bt.pairDevice":
        return { paired: true, address: p.address || "", name: p.name || "" };
      case "tienediaga.status":
        return { paired: mockTdPaired, deviceLabel: mockTdPaired ? "Windows Masaüstü" : "" };
      case "tienediaga.pairClaim":
        mockTdPaired = true;
        return { paired: true, deviceLabel: "Windows Masaüstü" };
      case "tienediaga.unpair":
        mockTdPaired = false;
        return { paired: false };
      case "ota.check":
        return { currentVersion: "1.7.8", latestVersion: "1.7.8", updateAvailable: false };
      case "ota.downloadAndVerify":
        return { verified: true, message: "Sürüm doğrulandı." };
      default:
        return { ok: true };
    }
  }

  function request(type, payload, timeoutMs) {
    if (!hasNativeBridge) {
      return new Promise(function (resolve, reject) {
        setTimeout(function () {
          Promise.resolve(mockResponse(type, payload)).then(resolve, reject);
        }, 30);
      });
    }

    reqCounter += 1;
    var requestId = "req_" + Date.now() + "_" + reqCounter;
    var timeout = typeof timeoutMs === "number" ? timeoutMs : 12000;

    return new Promise(function (resolve, reject) {
      var timer = setTimeout(function () {
        pending.delete(requestId);
        reject(new Error("Zaman aşımı: " + type));
      }, timeout);

      pending.set(requestId, { resolve: resolve, reject: reject, timer: timer });

      try {
        global.chrome.webview.postMessage({
          type: type,
          requestId: requestId,
          payload: payload || {}
        });
      } catch (err) {
        clearTimeout(timer);
        pending.delete(requestId);
        reject(err);
      }
    });
  }

  function send(type, payload) {
    if (!hasNativeBridge) return;
    try {
      global.chrome.webview.postMessage({
        type: type,
        payload: payload || {}
      });
    } catch (_) {}
  }

  function on(eventType, handler) {
    if (!listeners.has(eventType)) {
      listeners.set(eventType, new Set());
    }
    listeners.get(eventType).add(handler);
  }

  function off(eventType, handler) {
    var set = listeners.get(eventType);
    if (set) set.delete(handler);
  }

  function bindTitlebar(opts) {
    var dragEl = opts.dragEl;
    var minBtn = opts.minBtn;
    var maxBtn = opts.maxBtn;
    var closeBtn = opts.closeBtn;

    if (dragEl) {
      dragEl.addEventListener("mousedown", function (event) {
        if (event.button !== 0) return;
        send("window.drag", {});
      });
      dragEl.addEventListener("dblclick", function () {
        send("window.toggleMaximize", {});
      });
    }

    if (minBtn) {
      minBtn.addEventListener("click", function () {
        send("window.minimize", {});
      });
    }
    if (maxBtn) {
      maxBtn.addEventListener("click", function () {
        send("window.toggleMaximize", {});
      });
    }
    if (closeBtn) {
      closeBtn.addEventListener("click", function () {
        send("window.close", {});
      });
    }
  }

  global.OwlBridge = {
    isNative: hasNativeBridge,
    request: request,
    send: send,
    on: on,
    off: off,
    bindTitlebar: bindTitlebar
  };
})(window);
