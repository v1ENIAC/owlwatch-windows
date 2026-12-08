"use strict";

(function (global) {
  var VERT_SRC = [
    "attribute vec2 aPos;",
    "attribute vec2 aUv;",
    "uniform int uRotation;",
    "varying vec2 vUv;",
    "void main() {",
    "  vec2 uv = aUv;",
    "  if (uRotation == 1) {",
    "    uv = vec2(aUv.y, 1.0 - aUv.x);",
    "  } else if (uRotation == 2) {",
    "    uv = vec2(1.0 - aUv.x, 1.0 - aUv.y);",
    "  } else if (uRotation == 3) {",
    "    uv = vec2(1.0 - aUv.y, aUv.x);",
    "  }",
    "  vUv = uv;",
    "  gl_Position = vec4(aPos, 0.0, 1.0);",
    "}"
  ].join("\n");

  var FRAG_SRC = [
    "precision mediump float;",
    "uniform sampler2D uTex;",
    "uniform vec2 uTexelSize;",
    "uniform float uEnabled;",
    "uniform float uDenoise;",
    "uniform float uSharpness;",
    "uniform float uLowLight;",
    "varying vec2 vUv;",
    "",
    "float luma(vec3 c) {",
    "  return dot(c, vec3(0.2126, 0.7152, 0.0722));",
    "}",
    "",
    "void main() {",
    "  vec3 c = texture2D(uTex, vUv).rgb;",
    "  if (uEnabled < 0.5) {",
    "    gl_FragColor = vec4(c, 1.0);",
    "    return;",
    "  }",
    "",
    "  // Sample 3x3 neighborhood once",
    "  vec2 t = uTexelSize;",
    "  vec3 n  = texture2D(uTex, vUv + vec2( 0.0, -t.y)).rgb;",
    "  vec3 s  = texture2D(uTex, vUv + vec2( 0.0,  t.y)).rgb;",
    "  vec3 e  = texture2D(uTex, vUv + vec2( t.x,  0.0)).rgb;",
    "  vec3 w  = texture2D(uTex, vUv + vec2(-t.x,  0.0)).rgb;",
    "  vec3 ne = texture2D(uTex, vUv + vec2( t.x, -t.y)).rgb;",
    "  vec3 nw = texture2D(uTex, vUv + vec2(-t.x, -t.y)).rgb;",
    "  vec3 se = texture2D(uTex, vUv + vec2( t.x,  t.y)).rgb;",
    "  vec3 sw = texture2D(uTex, vUv + vec2(-t.x,  t.y)).rgb;",
    "",
    "  // Stage A: Edge-preserving 3x3 bilateral-style denoise",
    "  vec3 base = c;",
    "  if (uDenoise > 0.005) {",
    "    float sigma = mix(0.035, 0.145, uDenoise);",
    "    float inv2Sig2 = 1.0 / (2.0 * sigma * sigma);",
    "    vec3 sum = c * 1.0;",
    "    float wSum = 1.0;",
    "    vec3 d; float rw;",
    "",
    "    d = n  - c; rw = 0.75 * exp(-dot(d, d) * inv2Sig2); sum += n  * rw; wSum += rw;",
    "    d = s  - c; rw = 0.75 * exp(-dot(d, d) * inv2Sig2); sum += s  * rw; wSum += rw;",
    "    d = e  - c; rw = 0.75 * exp(-dot(d, d) * inv2Sig2); sum += e  * rw; wSum += rw;",
    "    d = w  - c; rw = 0.75 * exp(-dot(d, d) * inv2Sig2); sum += w  * rw; wSum += rw;",
    "    d = ne - c; rw = 0.50 * exp(-dot(d, d) * inv2Sig2); sum += ne * rw; wSum += rw;",
    "    d = nw - c; rw = 0.50 * exp(-dot(d, d) * inv2Sig2); sum += nw * rw; wSum += rw;",
    "    d = se - c; rw = 0.50 * exp(-dot(d, d) * inv2Sig2); sum += se * rw; wSum += rw;",
    "    d = sw - c; rw = 0.50 * exp(-dot(d, d) * inv2Sig2); sum += sw * rw; wSum += rw;",
    "",
    "    vec3 denoised = sum / wSum;",
    "    base = mix(c, denoised, clamp(uDenoise * 1.05, 0.0, 1.0));",
    "  }",
    "",
    "  // Stage B: AMD FidelityFX CAS-style contrast-adaptive sharpening",
    "  vec3 sharp = base;",
    "  if (uSharpness > 0.005) {",
    "    float lC = luma(base);",
    "    float lN = luma(n);",
    "    float lS = luma(s);",
    "    float lE = luma(e);",
    "    float lW = luma(w);",
    "    float minL = min(lC, min(min(lN, lS), min(lE, lW)));",
    "    float maxL = max(lC, max(max(lN, lS), max(lE, lW)));",
    "    float amp = sqrt(clamp(min(minL, 1.0 - maxL) / max(maxL, 0.001), 0.0, 1.0));",
    "    float peak = mix(0.0, -0.22, uSharpness);",
    "    float wCas = amp * peak;",
    "    vec3 crossSum = n + s + e + w;",
    "    sharp = clamp((base + crossSum * wCas) / (1.0 + 4.0 * wCas), 0.0, 1.0);",
    "    // Clamp subtle overshoot to local 4-neighbor range to prevent harsh halos",
    "    vec3 minRGB = min(base, min(min(n, s), min(e, w)));",
    "    vec3 maxRGB = max(base, max(max(n, s), max(e, w)));",
    "    sharp = clamp(sharp, minRGB - 0.04, maxRGB + 0.04);",
    "  }",
    "",
    "  // Stage C: Adaptive low-light shadow lift + micro-contrast S-curve + subtle vibrance",
    "  vec3 col = sharp;",
    "  if (uLowLight > 0.005) {",
    "    float y = luma(col);",
    "    float shadowMask = pow(1.0 - clamp(y, 0.0, 1.0), 2.15);",
    "    float highlightProtect = 1.0 - smoothstep(0.68, 0.98, y);",
    "    float lift = shadowMask * highlightProtect * uLowLight * 0.34;",
    "    col = clamp(col + vec3(lift), 0.0, 1.0);",
    "",
    "    // Gentle micro-contrast S-curve",
    "    vec3 sCurve = col * col * (3.0 - 2.0 * col);",
    "    col = mix(col, sCurve, uLowLight * 0.22);",
    "",
    "    // Subtle vibrance on low-saturation regions without clipping",
    "    float maxC = max(col.r, max(col.g, col.b));",
    "    float minC = min(col.r, min(col.g, col.b));",
    "    float sat = maxC - minC;",
    "    float vib = (1.0 - sat) * uLowLight * 0.16;",
    "    float gray = luma(col);",
    "    col = clamp(mix(vec3(gray), col, 1.0 + vib), 0.0, 1.0);",
    "  }",
    "",
    "  gl_FragColor = vec4(col, 1.0);",
    "}"
  ].join("\n");

  function compileShader(gl, type, source) {
    var shader = gl.createShader(type);
    if (!shader) return null;
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
      gl.deleteShader(shader);
      return null;
    }
    return shader;
  }

  function createProgram(gl) {
    var vs = compileShader(gl, gl.VERTEX_SHADER, VERT_SRC);
    var fs = compileShader(gl, gl.FRAGMENT_SHADER, FRAG_SRC);
    if (!vs || !fs) {
      if (vs) gl.deleteShader(vs);
      if (fs) gl.deleteShader(fs);
      return null;
    }
    var prog = gl.createProgram();
    if (!prog) return null;
    gl.attachShader(prog, vs);
    gl.attachShader(prog, fs);
    gl.linkProgram(prog);
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) {
      gl.deleteProgram(prog);
      return null;
    }
    return prog;
  }

  function computeTargetSize(srcW, srcH, rotationDeg, enabled) {
    var rot = ((rotationDeg % 360) + 360) % 360;
    var rotated = rot === 90 || rot === 270;
    var baseW = rotated ? srcH : srcW;
    var baseH = rotated ? srcW : srcH;

    if (enabled && Math.max(baseW, baseH) <= 960 && baseW > 0 && baseH > 0) {
      var maxScale = Math.min(2.0, 1920 / baseW, 1080 / baseH);
      var scale = Math.max(1.0, maxScale >= 1.5 ? Math.min(maxScale, 2.0) : maxScale);
      return {
        width: Math.min(1920, Math.round(baseW * scale)),
        height: Math.min(1080, Math.round(baseH * scale)),
        rotIndex: Math.floor(rot / 90) % 4
      };
    }

    return {
      width: baseW,
      height: baseH,
      rotIndex: Math.floor(rot / 90) % 4
    };
  }

  function clamp01(val) {
    var n = Number(val);
    if (isNaN(n)) return 0;
    if (n > 1) n = n / 100;
    return Math.max(0, Math.min(1, n));
  }

  function probeWebGLSupport(glOpts) {
    try {
      var probe = document.createElement("canvas");
      probe.width = 1;
      probe.height = 1;
      var pgl = probe.getContext("webgl2", glOpts) || probe.getContext("webgl", glOpts);
      if (!pgl) return false;
      var testProg = createProgram(pgl);
      if (!testProg) return false;
      pgl.deleteProgram(testProg);
      return true;
    } catch (_) {
      return false;
    }
  }

  function create(initialCanvas) {
    var canvas = initialCanvas;
    var gl = null;
    var ctx2d = null;
    var program = null;
    var vbo = null;
    var texture = null;
    var texW = 0;
    var texH = 0;
    var loc = null;
    var contextLost = false;
    var disposed = false;

    function swapToFresh2DCanvas() {
      if (ctx2d) return ctx2d;
      if (gl) {
        canvas.removeEventListener("webglcontextlost", onContextLost, false);
        canvas.removeEventListener("webglcontextrestored", onContextRestored, false);
        gl = null;
      }
      program = null;
      vbo = null;
      texture = null;
      texW = 0;
      texH = 0;

      if (canvas && canvas.parentNode) {
        var fresh = document.createElement("canvas");
        fresh.id = canvas.id || "viewer-canvas";
        fresh.className = canvas.className || "";
        fresh.width = canvas.width || 1280;
        fresh.height = canvas.height || 720;
        var ariaLabel = canvas.getAttribute("aria-label");
        if (ariaLabel) fresh.setAttribute("aria-label", ariaLabel);
        canvas.parentNode.replaceChild(fresh, canvas);
        canvas = fresh;
      }
      try {
        ctx2d = canvas.getContext("2d");
      } catch (_) {
        ctx2d = null;
      }
      return ctx2d;
    }

    function initWebGLResources() {
      if (!gl) return false;
      program = createProgram(gl);
      if (!program) return false;

      vbo = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
      // Interleaved: x, y, u, v (top-left origin UV)
      var verts = new Float32Array([
        -1, -1, 0, 1,
         1, -1, 1, 1,
        -1,  1, 0, 0,
         1,  1, 1, 0
      ]);
      gl.bufferData(gl.ARRAY_BUFFER, verts, gl.STATIC_DRAW);

      texture = gl.createTexture();
      texW = 0;
      texH = 0;
      gl.bindTexture(gl.TEXTURE_2D, texture);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

      loc = {
        aPos: gl.getAttribLocation(program, "aPos"),
        aUv: gl.getAttribLocation(program, "aUv"),
        uTex: gl.getUniformLocation(program, "uTex"),
        uTexelSize: gl.getUniformLocation(program, "uTexelSize"),
        uRotation: gl.getUniformLocation(program, "uRotation"),
        uEnabled: gl.getUniformLocation(program, "uEnabled"),
        uDenoise: gl.getUniformLocation(program, "uDenoise"),
        uSharpness: gl.getUniformLocation(program, "uSharpness"),
        uLowLight: gl.getUniformLocation(program, "uLowLight")
      };

      return true;
    }

    var glOpts = {
      alpha: false,
      antialias: false,
      depth: false,
      stencil: false,
      preserveDrawingBuffer: false,
      powerPreference: "high-performance"
    };

    if (probeWebGLSupport(glOpts)) {
      try {
        gl = canvas.getContext("webgl2", glOpts) || canvas.getContext("webgl", glOpts);
      } catch (_) {
        gl = null;
      }
      if (gl && !initWebGLResources()) {
        swapToFresh2DCanvas();
      }
    }

    // NEVER call getContext('2d') on a canvas that has an active WebGL context
    if (!gl && !ctx2d) {
      try {
        ctx2d = canvas.getContext("2d");
      } catch (_) {
        swapToFresh2DCanvas();
      }
    }

    function onContextLost(event) {
      event.preventDefault();
      contextLost = true;
      texW = 0;
      texH = 0;
    }

    function onContextRestored() {
      contextLost = false;
      texW = 0;
      texH = 0;
      if (gl && !disposed) {
        initWebGLResources();
      }
    }

    if (gl) {
      canvas.addEventListener("webglcontextlost", onContextLost, false);
      canvas.addEventListener("webglcontextrestored", onContextRestored, false);
    }

    function drawWebGL(bitmap, rotationDeg, cfg) {
      if (!gl || contextLost || !program || !texture) return;

      var enabled = Boolean(cfg && cfg.enabled);
      var size = computeTargetSize(bitmap.width, bitmap.height, rotationDeg || 0, enabled);
      if (canvas.width !== size.width || canvas.height !== size.height) {
        canvas.width = size.width;
        canvas.height = size.height;
      }

      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.useProgram(program);

      gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
      gl.enableVertexAttribArray(loc.aPos);
      gl.vertexAttribPointer(loc.aPos, 2, gl.FLOAT, false, 16, 0);
      gl.enableVertexAttribArray(loc.aUv);
      gl.vertexAttribPointer(loc.aUv, 2, gl.FLOAT, false, 16, 8);

      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, texture);
      gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
      if (bitmap.width === texW && bitmap.height === texH) {
        try {
          gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
        } catch (_) {
          texW = 0;
          texH = 0;
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
          texW = bitmap.width;
          texH = bitmap.height;
        }
      } else {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
        texW = bitmap.width;
        texH = bitmap.height;
      }

      gl.uniform1i(loc.uTex, 0);
      gl.uniform2f(loc.uTexelSize, 1.0 / Math.max(1, bitmap.width), 1.0 / Math.max(1, bitmap.height));
      gl.uniform1i(loc.uRotation, size.rotIndex);
      gl.uniform1f(loc.uEnabled, enabled ? 1.0 : 0.0);
      gl.uniform1f(loc.uDenoise, enabled ? clamp01(cfg.denoise) : 0.0);
      gl.uniform1f(loc.uSharpness, enabled ? clamp01(cfg.sharpness) : 0.0);
      gl.uniform1f(loc.uLowLight, enabled ? clamp01(cfg.lowLight) : 0.0);

      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }

    function draw2DFallback(bitmap, rotationDeg, cfg) {
      if (!ctx2d) return;
      var enabled = Boolean(cfg && cfg.enabled);
      var rot = ((rotationDeg || 0) % 360 + 360) % 360;
      var size = computeTargetSize(bitmap.width, bitmap.height, rot, enabled);
      if (canvas.width !== size.width || canvas.height !== size.height) {
        canvas.width = size.width;
        canvas.height = size.height;
      }

      ctx2d.save();
      ctx2d.clearRect(0, 0, canvas.width, canvas.height);
      if (enabled) {
        var ll = clamp01(cfg.lowLight);
        var sh = clamp01(cfg.sharpness);
        var brightness = (1.0 + ll * 0.22).toFixed(2);
        var contrast = (1.0 + sh * 0.14 + ll * 0.10).toFixed(2);
        var saturate = (1.0 + ll * 0.12).toFixed(2);
        ctx2d.filter = "brightness(" + brightness + ") contrast(" + contrast + ") saturate(" + saturate + ")";
      } else {
        ctx2d.filter = "none";
      }
      ctx2d.translate(canvas.width / 2, canvas.height / 2);
      ctx2d.rotate((rot * Math.PI) / 180);
      var drawW = (rot === 90 || rot === 270) ? canvas.height : canvas.width;
      var drawH = (rot === 90 || rot === 270) ? canvas.width : canvas.height;
      ctx2d.drawImage(bitmap, -drawW / 2, -drawH / 2, drawW, drawH);
      ctx2d.restore();
    }

    return {
      draw: function (bitmap, rotationDeg, config) {
        if (disposed || !bitmap) return;
        if (gl && !contextLost) {
          try {
            drawWebGL(bitmap, rotationDeg, config || {});
            return;
          } catch (_) {
            swapToFresh2DCanvas();
          }
        }
        if (!ctx2d) {
          swapToFresh2DCanvas();
        }
        draw2DFallback(bitmap, rotationDeg, config || {});
      },
      getCanvas: function () {
        return canvas;
      },
      isWebGL: function () {
        return Boolean(gl && !contextLost);
      },
      dispose: function () {
        disposed = true;
        if (gl) {
          canvas.removeEventListener("webglcontextlost", onContextLost, false);
          canvas.removeEventListener("webglcontextrestored", onContextRestored, false);
          if (texture) gl.deleteTexture(texture);
          if (vbo) gl.deleteBuffer(vbo);
          if (program) gl.deleteProgram(program);
          texture = null;
          vbo = null;
          program = null;
        }
      }
    };
  }

  global.OwlEnhancer = {
    create: create
  };
})(window);
