/* global Cesium
 *
 * Omega GCS globe stage. A CesiumJS viewer fed over the WebView2 bridge by
 * Services/GlobeHost.cs: the host ships data only (sync / fix / append / trim /
 * clear / trailVisible / offline) and learns the page's words back - ready, then
 * imagery when the tile source changes. All rendering decisions stay here, on
 * the page.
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

  // The station boots the page with ?theme=dark when the dark palette is applied
  // (Services/GlobeHost.cs); the appearance setting changes only on restart, so the
  // page classifies itself once and keeps every rendering decision for itself.
  const dark = new URLSearchParams(location.search).get("theme") === "dark";

  // Palette per theme: shell colour, marker fills and label outlines follow the
  // station brushes, and the imagery is dimmed for night reading instead of being
  // swapped - the vendored offline set takes the same treatment through styleLayer.
  const SKIN = dark
    ? {
        base: "#0b0f14",
        arrowFill: "#6EA8FF",
        gcsPoint: "#4C8DFF",
        gcsOutline: "#0B0F14",
        labelFill: "#E7EDF5",
        labelOutline: "#0B0F14",
        brightness: 0.45,
        saturation: 0.65,
        contrast: 1.05,
      }
    : {
        base: "#f1f5f9",
        arrowFill: NAVY,
        gcsPoint: "#2563EB",
        gcsOutline: "#FFFFFF",
        labelFill: "#0F2440",
        labelOutline: "#FFFFFF",
        brightness: 1.0,
        saturation: 1.0,
        contrast: 1.0,
      };

  /** The active palette's treatment for one imagery layer (identity in light). */
  function styleLayer(layer) {
    layer.brightness = SKIN.brightness;
    layer.saturation = SKIN.saturation;
    layer.contrast = SKIN.contrast;
    return layer;
  }

  const bridge = window.chrome && window.chrome.webview;

  // Token-free world imagery; swapping provider = this one line. When tiles stop
  // arriving the page falls back to the vendored NaturalEarthII set (see the
  // offline section below), so the globe keeps a world map with zero network.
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
    baseLayer: styleLayer(new Cesium.ImageryLayer(imageryProvider)),
    terrainProvider: new Cesium.EllipsoidTerrainProvider(),
  });
  viewer.scene.globe.depthTestAgainstTerrain = false;
  viewer.scene.globe.baseColor = Cesium.Color.fromCssColorString(SKIN.base);

  // TEMP diagnostics: tile pipeline state for the selftest meta file.
  window.__omega = { pending: -1, errors: 0, viewer, first: null, imagery: "online", order: [] };
  viewer.scene.globe.tileLoadProgressEvent.addEventListener((pending) => {
    window.__omega.pending = pending;
  });

  // ----- offline imagery ---------------------------------------------------
  // The primary OSM layer falls back to the NaturalEarthII world tiles that ship
  // inside the vendored CesiumJS (zero network) after a run of tile errors or when
  // the browser reports the station offline; the host can also force either mode
  // (sync / offline messages) for fields with no internet uplink at all.
  let offlineImagery = false;

  function useOfflineImagery() {
    if (offlineImagery) {
      return;
    }
    offlineImagery = true;
    window.__omega.imagery = "offline";
    window.__omega.order.push("offline@" + Math.round(performance.now()));
    viewer.imageryLayers.removeAll();

    // A trail fly-to may already be in the air (a fix can reach the page before the
    // sync that flags offline): cancel it and frame the mission area from a world
    // view instead - NaturalEarthII stops at country detail, so a camera parked on
    // the vehicle would paint only the globe's base colour.
    viewer.camera.cancelFlight();
    const carto = viewer.camera.positionCartographic;
    const anchor = fix
      ? [fix[1], fix[0]]
      : carto
        ? [Cesium.Math.toDegrees(carto.longitude), Cesium.Math.toDegrees(carto.latitude)]
        : null;
    if (anchor) {
      viewer.camera.flyTo({
        destination: Cesium.Cartesian3.fromDegrees(anchor[0], anchor[1], 14e6),
        duration: 1.2,
      });
    }

    // fromUrl is the supported entry point (the constructor wants pre-loaded
    // tilemapresource metadata and would sit unready forever): the local set loads
    // in milliseconds with no network.
    Cesium.TileMapServiceImageryProvider.fromUrl(
      "cesium/Assets/Textures/NaturalEarthII"
    )
      .then(function (provider) {
        window.__omega.order.push("tms-ready");
        // The link may have come back while the local tiles were loading.
        if (!offlineImagery) {
          return;
        }
        viewer.imageryLayers.removeAll();
        viewer.imageryLayers.addImageryLayer(styleLayer(new Cesium.ImageryLayer(provider)));
      })
      .catch(function () {
        window.__omega.order.push("tms-err");
        window.__omega.errors += 1;
      });

    if (bridge) {
      bridge.postMessage({ type: "imagery", mode: "offline" });
    }
  }

  function useOnlineImagery() {
    if (!offlineImagery) {
      return;
    }
    offlineImagery = false;
    window.__omega.imagery = "online";
    viewer.imageryLayers.removeAll();
    viewer.imageryLayers.addImageryLayer(styleLayer(new Cesium.ImageryLayer(imageryProvider)));
    if (bridge) {
      bridge.postMessage({ type: "imagery", mode: "online" });
    }
  }

  // A stray 404 must not blank the world: only a run of failures means the field
  // has no working tile source.
  imageryProvider.errorEvent.addEventListener(() => {
    window.__omega.errors += 1;
    if (window.__omega.errors >= 3) {
      useOfflineImagery();
    }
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
    ctx.fillStyle = SKIN.arrowFill;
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
      color: Cesium.Color.fromCssColorString(SKIN.gcsPoint),
      outlineColor: Cesium.Color.fromCssColorString(SKIN.gcsOutline),
      outlineWidth: 2,
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
    label: {
      text: "GCS",
      font: "600 13px system-ui, sans-serif",
      fillColor: Cesium.Color.fromCssColorString(SKIN.labelFill),
      outlineColor: Cesium.Color.fromCssColorString(SKIN.labelOutline),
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
    // Offline imagery stops at country detail: the operator keeps their own camera
    // and useOfflineImagery() pulls a closer one back to a world view instead.
    if (flown || !fix || offlineImagery) {
      return;
    }
    flown = true;
    window.__omega.order.push("fly@" + Math.round(performance.now()));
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
        window.__omega.order.push("sync" + (message.offline ? "+off" : "+on"));
        if (message.offline) {
          useOfflineImagery();
        }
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

      case "offline":
        if (message.value) {
          useOfflineImagery();
        } else {
          useOnlineImagery();
        }
        break;

      default:
        break;
    }
  }

  if (bridge) {
    bridge.addEventListener("message", onMessage);
    bridge.postMessage({ type: "ready" });
  }

  // The station's own link is the authority: come up offline when the machine is
  // already offline, and follow the OS link state afterwards.
  window.addEventListener("offline", useOfflineImagery);
  window.addEventListener("online", useOnlineImagery);
  if (!navigator.onLine) {
    useOfflineImagery();
  }
})();
