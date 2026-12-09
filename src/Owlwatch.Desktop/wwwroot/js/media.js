"use strict";

(function (global) {
  var activeStream = null;
  var captureTimer = null;
  var offscreenVideo = null;
  var offscreenCanvas = null;
  var offscreenCtx = null;
  var frameSeq = 0;
  var adaptiveQuality = 0.50;
  var targetIntervalMs = 67;
  var targetMaxWidth = 854;
  var targetMaxHeight = 480;
  var capturing = false;
  var captureGeneration = 0;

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
    var generation = captureGeneration;

    if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== "function") {
      throw new Error("Bu ortamda kamera erişimi desteklenmiyor.");
    }

    var opts = options || {};
    var targetFps = Math.max(1, Math.min(30, Number(opts.fps) || 15));
    targetIntervalMs = Math.max(33, Math.round(1000 / targetFps));
    targetMaxWidth = Number(opts.width) || 854;
    targetMaxHeight = Number(opts.height) || 480;

    var videoConstraints = {
      width: { ideal: targetMaxWidth },
      height: { ideal: targetMaxHeight },
      frameRate: { ideal: targetFps, max: 30 }
    };
    if (opts.deviceId) {
      videoConstraints.deviceId = { exact: opts.deviceId };
    }

    var stream = await navigator.mediaDevices.getUserMedia({
      video: videoConstraints,
      audio: false
    });
    if (generation !== captureGeneration) {
      stream.getTracks().forEach(function (track) { track.stop(); });
      return false;
    }
    activeStream = stream;

    // Strictly offscreen — NEVER attached to DOM (zero preview on #000000 screen)
    offscreenVideo = document.createElement("video");
    offscreenVideo.muted = true;
    offscreenVideo.playsInline = true;
    offscreenVideo.srcObject = activeStream;
    try {
      await offscreenVideo.play();
    } catch (err) {
      if (generation !== captureGeneration) return false;
      stopOffscreenCapture();
      throw err;
    }
    if (generation !== captureGeneration) return false;

    offscreenCanvas = document.createElement("canvas");
    offscreenCtx = offscreenCanvas.getContext("2d", { alpha: false });

    frameSeq = 0;
    adaptiveQuality = typeof opts.quality === "number" ? opts.quality : 0.68;
    capturing = true;

    function tickCapture() {
      if (!capturing || !offscreenVideo || !offscreenCtx) return;

      var vw = offscreenVideo.videoWidth || 0;
      var vh = offscreenVideo.videoHeight || 0;

      if (vw > 0 && vh > 0) {
        var scale = Math.min(1, targetMaxWidth / vw, targetMaxHeight / vh);
        var w = Math.max(2, Math.round(vw * scale) & ~1);
        var h = Math.max(2, Math.round(vh * scale) & ~1);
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
        captureTimer = setTimeout(tickCapture, targetIntervalMs);
      }
    }

    captureTimer = setTimeout(tickCapture, 80);
    return true;
  }

  function stopOffscreenCapture() {
    captureGeneration += 1;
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

  function setCaptureProfile(profile) {
    if (!profile || typeof profile !== "object") return;
    if (typeof profile.fps === "number" && profile.fps >= 1) {
      var clampedFps = Math.max(1, Math.min(30, profile.fps));
      targetIntervalMs = Math.max(33, Math.round(1000 / clampedFps));
    }
    if (typeof profile.quality === "number") {
      adaptiveQuality = Math.max(0.35, Math.min(0.88, profile.quality));
    }
    if (typeof profile.width === "number" && profile.width > 0) {
      targetMaxWidth = profile.width;
    }
    if (typeof profile.height === "number" && profile.height > 0) {
      targetMaxHeight = profile.height;
    }
  }

  global.OwlMedia = {
    enumerateDevices: enumerateDevices,
    startOffscreenCapture: startOffscreenCapture,
    stopOffscreenCapture: stopOffscreenCapture,
    setCaptureProfile: setCaptureProfile,
    createHalfDuplexAudio: createHalfDuplexAudio
  };
})(window);
