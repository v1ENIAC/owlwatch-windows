"use strict";

(function (global) {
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
    tieneDiagaUnlocked: false
  };
  var mockTdPaired = false;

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

  function mockResponse(type, payload) {
    switch (type) {
      case "settings.get":
        return Object.assign({}, mockSettings);
      case "settings.save":
        mockSettings = Object.assign({}, mockSettings, payload || {});
        return Object.assign({}, mockSettings);
      case "settings.pickBackground":
        return { cancelled: true, customBackgroundDataUrl: mockSettings.customBackgroundDataUrl };
      case "settings.resetBackground":
        mockSettings.customBackgroundDataUrl = "";
        return { customBackgroundDataUrl: "" };
      case "lan.getLocalIp":
        return { ip: "192.168.1.42", port: 41890 };
      case "bt.listPaired":
        return {
          devices: [
            { id: "BT-DEMO-01", name: "Önizleme Android Cihazı", address: "AA:BB:CC:11:22:33", connected: false }
          ]
        };
      case "tienediaga.status":
        return { paired: mockTdPaired, deviceLabel: mockTdPaired ? "Windows Masaüstü" : "" };
      case "tienediaga.pairClaim":
        mockTdPaired = true;
        return { paired: true, deviceLabel: "Windows Masaüstü" };
      case "tienediaga.unpair":
        mockTdPaired = false;
        return { paired: false };
      case "ota.check":
        return { currentVersion: "1.1.0", latestVersion: "1.1.0", updateAvailable: false };
      case "ota.downloadAndVerify":
        return { verified: true, message: "Sürüm doğrulandı." };
      default:
        return { ok: true };
    }
  }

  function request(type, payload, timeoutMs) {
    if (!hasNativeBridge) {
      return new Promise(function (resolve) {
        setTimeout(function () {
          resolve(mockResponse(type, payload));
        }, 40);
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
