import { useEffect, useRef } from 'react';
import L from 'leaflet';
import { COLORS } from './Header.jsx';

function dot(color) {
  return L.divIcon({
    className: '',
    iconSize: [14, 14],
    html: `<div style="width:12px;height:12px;border-radius:50%;background:${color};border:2px solid white;box-shadow:0 0 2px #333"></div>`,
  });
}

function numbered(nr, match) {
  return L.divIcon({
    className: '',
    iconSize: [26, 26],
    html: `<div style="width:24px;height:24px;border-radius:50%;background:${
      match ? '#2ca02c' : '#333'
    };color:#fff;text-align:center;line-height:24px;font-weight:700;border:2px solid white;box-shadow:0 0 3px #333">${nr}</div>`,
  });
}

const esc = (s) =>
  (s ?? '').toString().replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

// Karta med klara pins + numrerade kandidater för vald plats.
// Leaflet styrs imperativt via effects; React äger bara props.
export function MapView({ eventsGeo, place, onChoose }) {
  const divRef = useRef(null);
  const mapRef = useRef(null);
  const safeRef = useRef(null);
  const candRef = useRef(null);
  const chooseRef = useRef(onChoose);
  chooseRef.current = onChoose;

  useEffect(() => {
    const map = L.map(divRef.current).setView([62.5, 15], 5);
    if (window.LANTMATERIET_KEY) {
      L.tileLayer(
        'https://api.lantmateriet.se/open/topowebb-ccby/v1/wmts/token/{key}/?SERVICE=WMTS&REQUEST=GetTile&VERSION=1.0.0&LAYER=topowebb&STYLE=default&TILEMATRIXSET=3857&TILEMATRIX={z}&TILEROW={y}&TILECOL={x}&FORMAT=image/png',
        { key: window.LANTMATERIET_KEY, maxZoom: 18, attribution: '© Lantmäteriet' },
      ).addTo(map);
    } else {
      L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        maxZoom: 18,
        attribution: '© OpenStreetMap',
      }).addTo(map);
    }
    safeRef.current = L.layerGroup().addTo(map);
    candRef.current = L.layerGroup().addTo(map);
    map.on('popupopen', (e) => {
      const btn = e.popup.getElement()?.querySelector('[data-idx]');
      if (btn) btn.onclick = () => chooseRef.current(Number(btn.dataset.idx));
    });
    mapRef.current = map;
    return () => map.remove();
  }, []);

  // Klara händelser.
  useEffect(() => {
    const layer = safeRef.current;
    if (!layer) return;
    layer.clearLayers();
    for (const f of eventsGeo?.features ?? []) {
      const p = f.properties;
      if (p.lat == null || p.lon == null) continue;
      L.marker([p.lat, p.lon], { icon: dot(COLORS[p.gren] || '#999') })
        .bindPopup(
          `<strong>${esc(p.person)}</strong><br>${esc(p.typ)} ${esc(p.datum || '')}<br>${esc(p.plats_raw)}`,
        )
        .addTo(layer);
    }
  }, [eventsGeo]);

  // Kandidater för vald plats.
  useEffect(() => {
    const layer = candRef.current;
    const map = mapRef.current;
    if (!layer || !map) return;
    layer.clearLayers();
    if (!place) return;
    const bounds = [];
    place.kandidater.forEach((k, i) => {
      L.marker([k.lat, k.lon], { icon: numbered(i + 1, k.sockenmatch) })
        .bindPopup(
          `<strong>${i + 1}. ${esc(k.namn)}</strong> (${esc(k.typ)}, ${esc(k.socken)})<br>` +
            `${k.lat.toFixed(6)}, ${k.lon.toFixed(6)}<br><button data-idx="${i}">Välj denna</button>`,
        )
        .addTo(layer);
      bounds.push([k.lat, k.lon]);
    });
    if (place.vald_lat != null && place.vald_lon != null) bounds.push([place.vald_lat, place.vald_lon]);
    if (bounds.length) map.fitBounds(bounds, { padding: [40, 40] });
  }, [place]);

  return <div id="map" ref={divRef} />;
}
