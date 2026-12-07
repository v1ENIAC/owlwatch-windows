"use strict";

(function (global) {
  var activeStream = null;
  var captureTimer = null;
  var offscreenVideo = null;
  var offscreenCanvas = null;
  var offscreenCtx = null;
  var frameSeq = 0;
  var adaptiveQuality = 0.68;
  var capturing = false;

  async function enumerateDevices() {
    var result = { cameras: [], microphones: [], speakers: [] };
    if (!navigator.mediaDevices || typeof navigator.mediaDevices.enumerateDevices !== "function") {
      return result;
    }

    try {
      var list = await navigator.mediaDevices.enumerateDevices();
      list.forEach(function (dev) {
        var item = {
          deviceId: dev.deviceId || "",
          label: dev.label || ""
        };
        if (dev.kind === "videoinput") {
          item.label = item.label || ("Kamera " + (result.cameras.length + 1));
          result.cameras.push(item);
        } else if (dev.kind === "audioinput") {
          item.label = item.label || ("Mikrofon " + (result.microphones.length + 1));
          result.microphones.push(item);
        } else if (dev.kind === "audiooutput") {
          item.label = item.label || ("Hoparlör " + (result.speakers.length + 1));
          result.speakers.push(item);
        }
      });
    } catch (_) {}

    return result;
  }

  async function startOffscreenCapture(options) {
    stopOffscreenCapture();

    if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== "function") {
      throw new Error("Bu ortamda kamera erişimi desteklenmiyor.");
    }

    var opts = options || {};
    var targetFps = opts.fps || 18;
    var intervalMs = Math.max(45, Math.round(1000 / targetFps));

    var videoConstraints = {
      width: { ideal: opts.width || 1280 },
      height: { ideal: opts.height || 720 },
      frameRate: { ideal: targetFps, max: 24 }
    };
    if (opts.deviceId) {
      videoConstraints.deviceId = { exact: opts.deviceId };
    }

    activeStream = await navigator.mediaDevices.getUserMedia({
      video: videoConstraints,
      audio: false
    });

    // Strictly offscreen — NEVER attached to DOM (zero preview on #000000 screen)
    offscreenVideo = document.createElement("video");
    offscreenVideo.muted = true;
    offscreenVideo.playsInline = true;
    offscreenVideo.srcObject = activeStream;
    await offscreenVideo.play();

    offscreenCanvas = document.createElement("canvas");
    offscreenCtx = offscreenCanvas.getContext("2d", { alpha: false });

    frameSeq = 0;
    adaptiveQuality = typeof opts.quality === "number" ? opts.quality : 0.68;
    capturing = true;

    function tickCapture() {
      if (!capturing || !offscreenVideo || !offscreenCtx) return;

      var w = offscreenVideo.videoWidth || 0;
      var h = offscreenVideo.videoHeight || 0;

      if (w > 0 && h > 0) {
        if (offscreenCanvas.width !== w || offscreenCanvas.height !== h) {
          offscreenCanvas.width = w;
          offscreenCanvas.height = h;
        }

        var t0 = performance.now();
        offscreenCtx.drawImage(offscreenVideo, 0, 0, w, h);
        var dataUrl = offscreenCanvas.toDataURL("image/jpeg", adaptiveQuality);
        var encodeMs = performance.now() - t0;

        // Adaptive JPEG quality based on encode duration
        if (encodeMs > 38 && adaptiveQuality > 0.45) {
          adaptiveQuality = Math.max(0.45, adaptiveQuality - 0.04);
        } else if (encodeMs < 18 && adaptiveQuality < 0.76) {
          adaptiveQuality = Math.min(0.76, adaptiveQuality + 0.02);
        }

        var commaIdx = dataUrl.indexOf(",");
        var jpegBase64 = commaIdx >= 0 ? dataUrl.slice(commaIdx + 1) : dataUrl;

        frameSeq += 1;
        var framePayload = {
          jpegBase64: jpegBase64,
          seq: frameSeq,
          width: w,
          height: h
        };

        if (global.OwlBridge) {
          global.OwlBridge.send("broadcast.frame", framePayload);
        }
        if (typeof opts.onFrame === "function") {
          opts.onFrame(framePayload);
        }
      }

      if (capturing) {
        var idle = typeof opts.hasActiveConsumers === "function" && !opts.hasActiveConsumers();
        captureTimer = setTimeout(tickCapture, idle ? 1000 : intervalMs);
      }
    }

    captureTimer = setTimeout(tickCapture, 80);
  }

  function stopOffscreenCapture() {
    capturing = false;
    if (captureTimer) {
      clearTimeout(captureTimer);
      captureTimer = null;
    }
    if (offscreenVideo) {
      try {
        offscreenVideo.pause();
        offscreenVideo.srcObject = null;
      } catch (_) {}
      offscreenVideo = null;
    }
    if (activeStream) {
      activeStream.getTracks().forEach(function (track) {
        try {
          track.stop();
        } catch (_) {}
      });
      activeStream = null;
    }
    offscreenCanvas = null;
    offscreenCtx = null;
  }

  /**
   * Half-Duplex Audio Controller:
   * - Headphone listening starts OFF (audioEnabled = false) by default on every stream open.
   * - Turning Mic ON automatically mutes Headphone listening (audio = false) and saves prior state.
   * - Turning Mic OFF restores the previous Headphone state.
   * - Turning Headphone ON while Mic is ON automatically disables Mic.
   */
  function createHalfDuplexAudio(onChange) {
    var audioEnabled = false;
    var micEnabled = false;
    var prevAudioBeforeMic = false;

    function notify() {
      if (typeof onChange === "function") {
        onChange({ audioEnabled: audioEnabled, micEnabled: micEnabled });
      }
    }

    return {
      getState: function () {
        return { audioEnabled: audioEnabled, micEnabled: micEnabled };
      },
      toggleMic: function () {
        if (!micEnabled) {
          prevAudioBeforeMic = audioEnabled;
          micEnabled = true;
          audioEnabled = false;
        } else {
          micEnabled = false;
          audioEnabled = prevAudioBeforeMic;
        }
        notify();
        return { audioEnabled: audioEnabled, micEnabled: micEnabled };
      },
      toggleAudio: function () {
        if (micEnabled) {
          micEnabled = false;
          audioEnabled = true;
        } else {
          audioEnabled = !audioEnabled;
        }
        notify();
        return { audioEnabled: audioEnabled, micEnabled: micEnabled };
      },
      reset: function () {
        audioEnabled = false;
        micEnabled = false;
        prevAudioBeforeMic = false;
        notify();
      }
    };
  }

  global.OwlMedia = {
    enumerateDevices: enumerateDevices,
    startOffscreenCapture: startOffscreenCapture,
    stopOffscreenCapture: stopOffscreenCapture,
    createHalfDuplexAudio: createHalfDuplexAudio
  };
})(window);
