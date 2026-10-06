// Tunna wrappers runt minimal-API:et i Släktkarta/Server.cs
async function json(url, opt) {
  const r = await fetch(url, opt);
  const body = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(body.fel || `HTTP ${r.status}`);
  return body;
}

export const getOverview = () => json('/api/overview');
export const getReviewRows = () =>
  fetch('/api/granska').then(async (r) => {
    if (!r.ok) throw new Error('granskning saknas – kör --matcha-ortnamn');
    return r.json();
  });
export const getEvents = () =>
  fetch('/api/events').then((r) => (r.ok ? r.json() : null)).catch(() => null);

export const chooseCandidate = (plats_norm, index) =>
  json('/api/val', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ plats_norm, index }),
  });

export const uploadGed = (file) => {
  const fd = new FormData();
  fd.append('ged', file);
  return json('/api/upload', { method: 'POST', body: fd });
};

export const rematch = () => json('/api/matcha', { method: 'POST' });
