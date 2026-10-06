import { useCallback, useEffect, useMemo, useState } from 'react';
import { Header } from './components/Header.jsx';
import { PlaceList } from './components/PlaceList.jsx';
import { MapView } from './components/MapView.jsx';
import { CandidateDetail } from './components/CandidateDetail.jsx';
import { chooseCandidate, getEvents, getOverview, getReviewRows, rematch, uploadGed } from './api.js';

const isUncertain = (r) => r.status === 'kandidater' || r.status === 'saknas';
const isDone = (r) => r.status === 'saker' || r.status === 'godkand';

export default function App() {
  const [rows, setRows] = useState([]);
  const [overview, setOverview] = useState(null);
  const [eventsGeo, setEventsGeo] = useState(null);
  const [selected, setSelected] = useState(null);
  const [filter, setFilter] = useState('osakra');
  const [query, setQuery] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const loadAll = useCallback(async () => {
    const [g, o] = await Promise.all([getReviewRows(), getOverview()]);
    setRows(g);
    setOverview(o);
    setEventsGeo(await getEvents());
    return g;
  }, []);

  useEffect(() => {
    loadAll()
      .then((g) => {
        const first = g.find(isUncertain);
        if (first) setSelected(first.plats_norm);
      })
      .catch((e) => setError(e.message));
  }, [loadAll]);

  const visible = useMemo(() => {
    const q = query.trim().toLowerCase();
    return rows.filter((r) => {
      if (q && !(r.plats_norm.toLowerCase().includes(q) || `${r.gard_giss} ${r.socken_giss}`.toLowerCase().includes(q)))
        return false;
      if (filter === 'osakra') return isUncertain(r);
      if (filter === 'klara') return isDone(r);
      return true;
    });
  }, [rows, filter, query]);

  const place = rows.find((r) => r.plats_norm === selected) ?? null;

  const nextUncertain = useCallback(
    (after) => {
      const rest = rows.filter(isUncertain);
      if (!rest.length) return null;
      if (!after) return rest[0];
      const i = rest.findIndex((r) => r.plats_norm === after);
      return rest[(i + 1) % rest.length];
    },
    [rows],
  );

  const applyChoice = useCallback(
    async (norm, index) => {
      const upd = await chooseCandidate(norm, index);
      setRows((prev) =>
        prev.map((r) =>
          r.plats_norm === norm
            ? { ...r, status: upd.status, vald_lat: upd.vald_lat, vald_lon: upd.vald_lon, vald_beskrivning: upd.vald_beskrivning }
            : r,
        ),
      );
      setOverview(upd.oversikt);
      setEventsGeo(await getEvents());
      const n = nextUncertain(norm);
      setSelected(n ? n.plats_norm : norm);
    },
    [nextUncertain],
  );

  const handleChoose = useCallback((i) => {
    if (!place) return;
    setError('');
    applyChoice(place.plats_norm, i).catch((e) => setError(e.message));
  }, [place, applyChoice]);

  const handleNext = useCallback(() => {
    const n = nextUncertain(selected);
    if (n) setSelected(n.plats_norm);
  }, [nextUncertain, selected]);

  // Kortkommandon: 1-6 väljer kandidat, n = nästa.
  useEffect(() => {
    const onKey = (e) => {
      if (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT') return;
      if (e.key >= '1' && e.key <= '6') {
        const i = Number(e.key) - 1;
        if (place && i < place.kandidater.length) handleChoose(i);
      } else if (e.key === 'n') handleNext();
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [place, handleChoose, handleNext]);

  const handleUpload = async (file) => {
    setBusy(true);
    setError('');
    try {
      const j = await uploadGed(file);
      alert(`GED inläst: ${j.personer} personer. ${j.matchning}`);
      const g = await loadAll();
      const first = g.find(isUncertain);
      setSelected(first ? first.plats_norm : null);
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy(false);
    }
  };

  const handleRematch = async () => {
    setBusy(true);
    setError('');
    try {
      const j = await rematch();
      setOverview(j.oversikt);
      await loadAll();
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <Header
        overview={overview}
        filter={filter}
        onFilter={setFilter}
        query={query}
        onQuery={setQuery}
        onUpload={handleUpload}
        onRematch={handleRematch}
        busy={busy}
      />
      {error && <div style={{ padding: '6px 12px', background: '#f8d7da', fontSize: 13 }}>{error}</div>}
      <main>
        <PlaceList rows={visible} selected={selected} onSelect={setSelected} />
        <div id="hoger">
          <MapView eventsGeo={eventsGeo} place={place} onChoose={handleChoose} />
          <CandidateDetail place={place} onChoose={handleChoose} onReject={() => place && applyChoice(place.plats_norm, -1).catch((e) => setError(e.message))} onNext={handleNext} />
        </div>
      </main>
      <footer>Ortnamnsdata © Lantmäteriet (CC BY 4.0) · Bakgrund: Topowebb med nyckel, annars OpenStreetMap</footer>
    </>
  );
}
