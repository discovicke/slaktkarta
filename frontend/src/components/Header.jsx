import { useRef } from 'react';

export const COLORS = {
  proband: '#000',
  foraldrar: '#666',
  farfar: '#1f77b4',
  farmor: '#ff7f0e',
  morfar: '#2ca02c',
  mormor: '#d62728',
  ovrigt: '#9467bd',
};

export function Header({ overview, filter, onFilter, query, onQuery, onUpload, onRematch, busy }) {
  const fileRef = useRef(null);
  const klara = overview?.klara ?? 0;
  const tot = overview?.platser ?? 0;
  return (
    <header>
      <h1>Släktkarta</h1>
      <span>
        {overview
          ? `${klara} av ${tot} platser klara · ${overview.events_klara ?? 0} av ${overview.events_total ?? 0} händelser på kartan · ${overview.kandidater ?? 0} att granska`
          : 'Laddar…'}
      </span>
      <span id="bar">
        <div style={{ width: tot ? `${(100 * klara) / tot}%` : '0' }} />
      </span>
      <span className="tools">
        <select value={filter} onChange={(e) => onFilter(e.target.value)} title="Filter">
          <option value="osakra">Osäkra (att granska)</option>
          <option value="alla">Alla platser</option>
          <option value="klara">Klara (säkra + godkända)</option>
        </select>
        <input
          type="search"
          placeholder="Sök plats…"
          size="16"
          value={query}
          onChange={(e) => onQuery(e.target.value)}
        />
        <button onClick={onRematch} disabled={busy} title="Kör om matchningen mot Ortnamn-registret">
          Matcha om
        </button>
        <button onClick={() => fileRef.current?.click()} disabled={busy}>
          Ladda upp GED…
        </button>
        <input
          type="file"
          ref={fileRef}
          accept=".ged,.GED"
          hidden
          onChange={(e) => {
            const f = e.target.files?.[0];
            e.target.value = '';
            if (f) onUpload(f);
          }}
        />
      </span>
    </header>
  );
}
