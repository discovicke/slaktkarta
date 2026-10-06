function isDone(status) {
  return status === 'saker' || status === 'godkand';
}

export function PlaceList({ rows, selected, onSelect }) {
  if (!rows.length) {
    return (
      <div id="lista">
        <p style={{ padding: 12, color: '#666' }}>Inga platser med detta filter. Byt till ”Alla platser”.</p>
      </div>
    );
  }
  return (
    <div id="lista">
      {rows.map((r) => (
        <div
          key={r.plats_norm}
          className={'rad' + (r.plats_norm === selected ? ' vald' : '') + (isDone(r.status) ? ' klar' : '')}
          onClick={() => onSelect(r.plats_norm)}
        >
          <div className="t">
            {r.plats_norm}
            <span className={`chip ${r.status}`}>{r.status}</span>
          </div>
          <div className="m">
            {r.antal} händelser · {r.gard_giss} {r.socken_giss} · {r.kandidater.length} kandidater
            {r.osaker === 'ja' ? ' · osäker plats' : ''}
          </div>
        </div>
      ))}
    </div>
  );
}
