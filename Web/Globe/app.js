/* global Cesium
 *
 * Omega GCS globe stage. A CesiumJS viewer fed over the WebView2 bridge by
 * Services/GlobeHost.cs: the host ships data only (sync / fix / append / trim /
 * clear / trailVisible) and learns one word back - ready, which asks for the
 * initial snapshot. All rendering decisions stay here, on the page.
 *
 * Geometry conventions match the rest of the station: degrees with baro
 * altitude, trail in #FF9933 orange, vehicle heading derived from consecutive
 * fixes (compass degrees -> radians, clockwise from north, which is exactly the
 * sign Cesium rotates billboard images).
 */
(() => {
  "use strict";

  const TRAIL_COLOR = Cesium.Color.fromCssColorString("#FF9933");
  const NAVY = "#1E3A5F";

  // Token-free world imagery; swapping provider = this one line (offline tile sets
  // arrive with the offline stage of the roadmap).
  const imageryProvider = new Cesium.UrlTemplateImageryProvider({
    url: "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
    maximumLevel: 19,
    credit: "© OpenStreetMap contributors",
  });

  const viewer = new Cesium.Viewer("globe", {
    baseLayerPicker: false,
    geocoder: false,
    homeButton: false,
    sceneModePicker: false,
    navigationHelpButton: false,
    animation: false,
    timeline: false,
    fullscreenButton: false,
    infoBox: false,
    selectionIndicator: false,
    baseLayer: new Cesium.ImageryLayer(imageryProvider),
    terrainProvider: new Cesium.EllipsoidTerrainProvider(),
  });
  viewer.scene.globe.depthTestAgainstTerrain = false;
  viewer.scene.globe.baseColor = Cesium.Color.fromCssColorString("#f1f5f9");

  // TEMP diagnostics: tile pipeline state for the selftest meta file.
  window.__omega = { pending: -1, errors: 0, viewer, first: null };
  viewer.scene.globe.tileLoadProgressEvent.addEventListener((pending) => {
    window.__omega.pending = pending;
  });
  imageryProvider.errorEvent.addEventListener(() => {
    window.__omega.errors += 1;
  });

  // ----- state (mirrors the host's messages) ------------------------------
  let trail = []; // flat [lat, lon, alt, lat, lon, alt, ...]
  let trailCache = [];
  let trailDirty = true;
  let fix = null; // [lat, lon, alt] or null
  let gcs = null; // [lat, lon] or null
  let heading = 0; // radians clockwise from north
  let flown = false;

  // ----- entities ----------------------------------------------------------

  // Rebuilt only when the trail changed; CallbackProperty is polled per frame,
  // so caching keeps a 5000-point trail at rendering cost, not parsing cost.
  const trailPositions = new Cesium.CallbackProperty(() => {
    if (trailDirty) {
      trailCache = trail.length >= 6 ? fromLlh(trail) : [];
      trailDirty = false;
    }
    return trailCache.length >= 2 ? trailCache : undefined;
  }, false);

  const trailEntity = viewer.entities.add({
    polyline: {
      positions: trailPositions,
      width: 5,
      material: TRAIL_COLOR,
      arcType: Cesium.ArcType.NONE,
    },
  });

  function arrowImage() {
    const size = 64;
    const canvas = document.createElement("canvas");
    canvas.width = size;
    canvas.height = size;
    const ctx = canvas.getContext("2d");
    ctx.translate(size / 2, size / 2);
    ctx.beginPath(); // nose up = north when rotation is 0
    ctx.moveTo(0, -28);
    ctx.lineTo(17, 14);
    ctx.lineTo(0, 6);
    ctx.lineTo(-17, 14);
    ctx.closePath();
    ctx.fillStyle = NAVY;
    ctx.fill();
    ctx.lineWidth = 4;
    ctx.strokeStyle = "rgba(255,255,255,0.95)";
    ctx.stroke();
    return canvas.toDataURL("image/png");
  }

  viewer.entities.add({
    show: new Cesium.CallbackProperty(() => fix !== null, false),
    position: new Cesium.CallbackProperty(
      () => (fix ? Cesium.Cartesian3.fromDegrees(fix[1], fix[0], fix[2]) : undefined),
      false
    ),
    billboard: {
      image: arrowImage(),
      width: 42,
      height: 42,
      rotation: new Cesium.CallbackProperty(() => heading, false),
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
  });

  viewer.entities.add({
    show: new Cesium.CallbackProperty(() => gcs !== null, false),
    position: new Cesium.CallbackProperty(
      () => (gcs ? Cesium.Cartesian3.fromDegrees(gcs[1], gcs[0], 0) : undefined),
      false
    ),
    point: {
      pixelSize: 11,
      color: Cesium.Color.fromCssColorString("#2563EB"),
      outlineColor: Cesium.Color.WHITE,
      outlineWidth: 2,
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
    label: {
      text: "GCS",
      font: "600 13px system-ui, sans-serif",
      fillColor: Cesium.Color.fromCssColorString("#0F2440"),
      outlineColor: Cesium.Color.WHITE,
      outlineWidth: 3,
      style: Cesium.LabelStyle.FILL_AND_OUTLINE,
      pixelOffset: new Cesium.Cartesian2(0, -22),
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
  });

  // ----- helpers ------------------------------------------------------------

  // The bridge speaks wire order [lat, lon, alt]; Cesium's from*Degrees helpers take
  // longitude first - converting here, once, keeps every consumer lat-first above.
  function fromLlh(flat) {
    const out = new Array(flat.length);
    for (let i = 0; i < flat.length; i += 3) {
      out[i] = flat[i + 1];
      out[i + 1] = flat[i];
      out[i + 2] = flat[i + 2];
    }
    return Cesium.Cartesian3.fromDegreesArrayHeights(out);
  }

  /** Initial bearing from `from` to `to` ([lat, lon] degrees), radians clockwise from north. */
  function bearing(from, to) {
    const phi1 = Cesium.Math.toRadians(from[0]);
    const phi2 = Cesium.Math.toRadians(to[0]);
    const deltaLambda = Cesium.Math.toRadians(to[1] - from[1]);
    const y = Math.sin(deltaLambda) * Math.cos(phi2);
    const x = Math.cos(phi1) * Math.sin(phi2) - Math.sin(phi1) * Math.cos(phi2) * Math.cos(deltaLambda);
    return Math.atan2(y, x);
  }

  // The operator's camera is never fought: one fly-to on the first known fix frames
  // the whole trail (bounding sphere + margin), everything after that is theirs to orbit.
  function maybeFly() {
    if (flown || !fix) {
      return;
    }
    flown = true;
    const samples = trail.length >= 3 ? trail.slice() : [];
    samples.push(fix[0], fix[1], fix[2]);
    const sphere = Cesium.BoundingSphere.fromPoints(fromLlh(samples));
    // TEMP diagnostics: what the fly actually saw (selftest meta file).
    const sc = Cesium.Cartographic.fromCartesian(sphere.center);
    window.__omega.sphere = {
      len: trail.length,
      sLen: samples.length,
      first12: samples.slice(0, 12),
      lat: Math.round(sc.latitude * 180 / Math.PI * 100) / 100,
      lon: Math.round(sc.longitude * 180 / Math.PI * 100) / 100,
      r: Math.round(sphere.radius),
    };
    viewer.camera.flyToBoundingSphere(sphere, {
      offset: new Cesium.HeadingPitchRange(
        0,
        Cesium.Math.toRadians(-65),
        sphere.radius * 3.0 + 600
      ),
      duration: 1.3,
    });
  }

  // ----- bridge -------------------------------------------------------------

  function onMessage(event) {
    const message = event.data;
    if (!message || typeof message !== "object") {
      return;
    }

    switch (message.type) {
      case "sync": {
        trail = Array.isArray(message.trail) ? message.trail.flat() : [];
        trailDirty = true;
        fix = message.fix || null;
        gcs = message.gcs || null;
        trailEntity.show = message.trailVisible !== false;
        window.__omega.first = (message.trail && message.trail[0]) || null;
        const n = trail.length;
        if (fix && n >= 6) {
          heading = bearing([trail[n - 6], trail[n - 5]], [trail[n - 3], trail[n - 2]]);
        }
        maybeFly();
        break;
      }

      case "fix": {
        const next = message.fix || null;
        if (fix && next) {
          const angle = bearing(fix, next);
          if (Number.isFinite(angle)) {
            heading = angle;
          }
        }
        fix = next;
        if (message.gcs) {
          gcs = message.gcs;
        }
        maybeFly();
        break;
      }

      case "append": {
        const points = message.points || [];
        for (const point of points) {
          trail.push(point[0], point[1], point[2]);
        }
        trailDirty = true;
        break;
      }

      case "trim":
        trail.splice(0, Math.max(0, message.count | 0) * 3);
        trailDirty = true;
        break;

      case "clear":
        trail = [];
        trailDirty = true;
        break;

      case "trailVisible":
        trailEntity.show = message.value !== false;
        break;

      default:
        break;
    }
  }

  const bridge = window.chrome && window.chrome.webview;
  if (bridge) {
    bridge.addEventListener("message", onMessage);
    bridge.postMessage({ type: "ready" });
  }
})();
