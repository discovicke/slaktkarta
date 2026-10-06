const esc = (s) =>
  (s ?? '').toString().replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

// Detaljpanel för vald plats: kandidat-tabell + avvisa/hoppa över.
export function CandidateDetail({ place, onChoose, onReject, onNext }) {
  if (!place) {
    return (
      <div id="detalj">
        <p>
          Välj en plats i listan. Klicka en kandidat i tabellen eller på kartan för att godkänna.{' '}
          <kbd>1</kbd>–<kbd>6</kbd> väljer, <kbd>n</kbd> nästa.
        </p>
      </div>
    );
  }
  return (
    <div id="detalj">
      <h2>
        {esc(place.plats_norm)} <span className={`chip ${place.status}`}>{place.status}</span>
      </h2>
      <div className="meta">
        {place.antal} händelser · gård: <strong>{esc(place.gard_giss) || '–'}</strong> · socken:{' '}
        <strong>{esc(place.socken_giss) || '–'}</strong>
        {place.exempel ? ` · ex: ${esc(place.exempel)}` : ''}
        {place.osaker === 'ja' ? ' · osäker plats i GEDCOM (!/?)' : ''}
        {place.vald_beskrivning ? (
          <>
            <br />
            Vald: {esc(place.vald_beskrivning)} ({place.vald_lat?.toFixed(6)},{' '}
            {place.vald_lon?.toFixed(6)})
          </>
        ) : null}
      </div>
      {place.kandidater.length ? (
        <>
          <table className="kand">
            <thead>
              <tr>
                <th></th>
                <th>Namn</th>
                <th>Typ</th>
                <th>Socken</th>
                <th>Koordinat</th>
                <th></th>
              </tr>
            </thead>
            <tbody>
              {place.kandidater.map((k, i) => (
                <tr key={i} className={k.sockenmatch ? 'match' : ''}>
                  <td>
                    <span className="nrbricka">{i + 1}</span>
                  </td>
                  <td>{k.namn}</td>
                  <td>{k.typ}</td>
                  <td>
                    {k.socken}
                    {k.sockenmatch ? ' ✓' : ''}
                  </td>
                  <td>
                    {k.lat.toFixed(5)}, {k.lon.toFixed(5)}
                  </td>
                  <td>
                    <button className="primar" onClick={() => onChoose(i)}>
                      Välj
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          <div className="nav">
            <button onClick={onReject}>Ingen stämmer</button>
            <button onClick={onNext}>Hoppa över (n)</button>
            <span style={{ fontSize: 12, color: '#666' }}>
              Grön rad = sockenmatch. Klick på kartmarkör visar också Välj-knapp.
            </span>
          </div>
        </>
      ) : (
        <>
          <p>Inga träffar i Ortnamn-registret. Kontrollera stavning i GEDCOM eller avvisa platsen.</p>
          <div className="nav">
            <button onClick={onReject}>Avvisa</button>
            <button onClick={onNext}>Nästa (n)</button>
          </div>
        </>
      )}
    </div>
  );
}
