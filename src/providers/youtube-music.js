// Injected into music.youtube.com. Uses the page's own API and player.
window.__ytm = (() => {
  const t = (en, es) => window.__ytm_es ? es : en;
  const $ = s => document.querySelector(s);
  const mp = () => $('#movie_player');
  const api = (path, data) => $('ytmusic-app').networkManager.fetch(path, data);
  const store = () => { const q = $('ytmusic-player-queue').queue.store; return q.store || q; };
  const textOf = t => ((t && t.runs) || []).map(r => r.text).join('');
  // YouTube serves two player layouts: the classic one (player-bar) and a new one (wiz-player-controls).
  const control = (classic, modern) => {
    const b = $('ytmusic-player-bar ' + classic);
    if (b) return b.querySelector('button') || b;
    const n = modern([...document.querySelectorAll('ytmusic-wiz-player-controls button')]);
    if (!n) throw new Error(t('YouTube changed this control', 'YouTube cambio este control'));
    return n;
  };
  const likeButton = () => $('like-button-view-model button');

  // Walks the response and collects the nodes with that key, without relying on the exact structure.
  function findNodes(x, key, out = []) {
    if (!x || typeof x !== 'object') return out;
    if (x[key]) { out.push(x[key]); return out; }
    for (const k in x) findNodes(x[k], key, out);
    return out;
  }

  // Medium square thumbnail: enough for the card and quick to download.
  const thumbnailOf = x => {
    const l = findNodes(x, 'thumbnails')[0] || [];
    const m = l.find(t => t.width >= 100) || l[l.length - 1];
    return m ? m.url : '';
  };

  function toSong(r) {
    const cols = (r.flexColumns || []).map(c => textOf(c.musicResponsiveListItemFlexColumnRenderer.text));
    const fixed = (r.fixedColumns || []).map(c => textOf(c.musicResponsiveListItemFixedColumnRenderer.text)).join('');
    const w = findNodes(r.overlay, 'watchEndpoint')[0] || findNodes(r.flexColumns, 'watchEndpoint')[0];
    const id = (r.playlistItemData && r.playlistItemData.videoId) || (w && w.videoId);
    if (!id) return null;
    const parts = (cols[1] || '').split(' • ');
    let dur = fixed;
    if (!dur && /^\d+(:\d\d)+$/.test(parts[parts.length - 1])) dur = parts.pop();
    return { id, title: cols[0] || '', artist: parts.join(' · '), dur, img: thumbnailOf(r.thumbnail) };
  }
  const toSongs = r => findNodes(r, 'musicResponsiveListItemRenderer').map(toSong).filter(Boolean);

  function nextPage(r) {
    const c = findNodes(r, 'continuationCommand')[0] || findNodes(r, 'nextContinuationData')[0];
    return c && (c.token || c.continuation);
  }

  const idOf = x => (x.playlistPanelVideoRenderer || findNodes(x, 'playlistPanelVideoRenderer')[0] || {}).videoId;
  // After shuffling, selectedItemIndex is stale: trust the song that is actually playing.
  // Each item knows whether it is the selected one. selectedItemIndex is only right until the queue is edited.
  function currentIndex() {
    const q = store().getState().queue, id = (mp().getVideoData() || {}).video_id;
    const marked = q.items.findIndex(x => (x.playlistPanelVideoRenderer || findNodes(x, 'playlistPanelVideoRenderer')[0] || {}).selected);
    const i = marked < 0 ? q.selectedItemIndex : marked;
    if (q.items[i] && idOf(q.items[i]) === id) return i;
    const j = q.items.findIndex(x => idOf(x) === id);
    return j < 0 ? i : j;
  }

  // Where that song is now: the queue may have changed since it was shown.
  function findInQueue(i, id) {
    const items = store().getState().queue.items;
    if (id && (!items[i] || idOf(items[i]) !== id)) i = items.findIndex(x => idOf(x) === id);
    if (i < 0 || i >= items.length) throw new Error(t('That song is no longer in the queue', 'Esa cancion ya no esta en la cola'));
    return i;
  }

  function coverUrl() {
    const q = store().getState().queue.items[currentIndex()];
    const r = q && (q.playlistPanelVideoRenderer || findNodes(q, 'playlistPanelVideoRenderer')[0]);
    const l = (r && r.thumbnail && r.thumbnail.thumbnails) || [];
    const m = l.find(x => x.width >= 120) || l[l.length - 1];
    return m ? m.url : '';
  }

  return {
    state() {
      const p = mp(), s = store().getState(), v = p.getVideoData() || {}, q = s.queue;
      const like = $('ytmusic-player-bar ytmusic-like-button-renderer');
      return {
        signedIn: !!ytcfg.get('LOGGED_IN'), id: v.video_id || '', title: v.title || '', artist: v.author || '',
        img: coverUrl(),
        playing: p.getPlayerState() === 1 || (p.classList.contains('ad-showing') && !!$('video') && !$('video').paused), loading: p.getPlayerState() === 3,
        t: p.getCurrentTime() || 0, d: p.getDuration() || 0, vol: p.getVolume(),
        ad: p.classList.contains('ad-showing'),
        liked: like ? like.getAttribute('like-status') === 'LIKE' : (likeButton() || document.body).getAttribute('aria-pressed') === 'true',
        repeat: q.repeatMode || 'NONE', index: currentIndex(), queued: q.items.length
      };
    },
    // Who is signed in, to show it in the settings.
    async account() {
      const h = findNodes(await api('/account/account_menu', {}), 'activeAccountHeaderRenderer')[0];
      if (!h) throw new Error(t('YouTube did not send the account', 'YouTube no envio la cuenta'));
      return { name: textOf(h.accountName), handle: textOf(h.channelHandle) || textOf(h.email), img: thumbnailOf(h.accountPhoto) };
    },
    async search(q) {
      return toSongs(await api('/search', { query: q, params: 'EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D' }));
    },
    // What YouTube Music recommends on its home page: single songs and videos.
    async recommended() {
      const out = new Map();
      let r = await api('/browse', { browseId: 'FEmusic_home' });
      for (let i = 0; r && i < 4; i++) {
        for (const c of toSongs(r)) if (!out.has(c.id)) out.set(c.id, c);
        for (const n of findNodes(r, 'musicTwoRowItemRenderer')) {
          const w = n.navigationEndpoint && n.navigationEndpoint.watchEndpoint;
          if (w && w.videoId && !out.has(w.videoId)) out.set(w.videoId, { id: w.videoId, title: textOf(n.title), artist: textOf(n.subtitle).split(' • ')[0], dur: '', img: thumbnailOf(n.thumbnailRenderer) });
        }
        if (out.size >= 40) break;
        const c = nextPage(r);
        r = c ? await api('/browse', { continuation: c }) : null;
      }
      return [...out.values()].slice(0, 60);
    },
    async playlists() {
      const out = [];
      let r = await api('/browse', { browseId: 'FEmusic_liked_playlists' });
      for (let i = 0; r && i < 10; i++) {
        for (const n of findNodes(r, 'musicTwoRowItemRenderer')) {
          const b = n.navigationEndpoint && n.navigationEndpoint.browseEndpoint;
          if (b && b.browseId.startsWith('VL')) out.push({ id: b.browseId.slice(2), title: textOf(n.title), artist: textOf(n.subtitle).split(' • ').join(' · '), dur: '', img: thumbnailOf(n.thumbnailRenderer) });
        }
        const c = nextPage(r);
        r = c ? await api('/browse', { continuation: c }) : null;
      }
      return out;
    },
    // One page (about 100 songs). "more" is the key to request the next one.
    async playlistPage(id, key) {
      const r = await api('/browse', key ? { continuation: key } : { browseId: 'VL' + id });
      // The suggestions at the end are in another section and are not part of the playlist.
      const own = key ? r : findNodes(r, 'musicPlaylistShelfRenderer')[0];
      return { items: toSongs(own || r), more: (own && nextPage(own)) || '' };
    },
    async playlist(id) {
      const out = [];
      let key = '';
      for (let i = 0; i < 10; i++) { // up to about 1000 songs
        const p = await this.playlistPage(id, key);
        out.push(...p.items);
        if (!(key = p.more)) break;
      }
      return out;
    },
    // Song lyrics. Only YouTube Music's mobile catalog has timings; without them, the lyrics are static.
    async lyrics(id) {
      const nothing = { lines: [], synced: false, source: '' };
      const b = findNodes(await api('/next', { videoId: id }), 'browseId').find(x => String(x).startsWith('MPLY'));
      if (!b) return nothing;
      try {
        const r = await fetch('/youtubei/v1/browse?prettyPrint=false', {
          method: 'POST', credentials: 'omit', headers: { 'content-type': 'application/json' },
          body: JSON.stringify({ browseId: b, context: { client: { clientName: 'ANDROID_MUSIC', clientVersion: '7.21.50', hl: window.__ytm_es ? 'es' : 'en' } } })
        });
        const j = await r.json(), l = findNodes(j, 'timedLyricsData')[0] || [];
        if (l.length) return {
          lines: l.map(x => ({ t: x.cueRange ? +x.cueRange.startTimeMilliseconds / 1000 : 0, x: x.lyricLine || '' })),
          synced: l.every(x => x.cueRange), source: findNodes(j, 'sourceMessage')[0] || ''
        };
      } catch (e) { /* fall back to the static lyrics */ }
      const d = findNodes(await api('/browse', { browseId: b }), 'musicDescriptionShelfRenderer')[0];
      return d ? { lines: textOf(d.description).split(/\r?\n/).map(x => ({ t: 0, x })), synced: false, source: textOf(d.footer) } : nothing;
    },
    // Replaces the queue with similar songs without touching the current one: starting the radio with "playSong" would restart it.
    async radio() {
      const st = store(), Q = () => st.getState().queue, id = (mp().getVideoData() || {}).video_id;
      if (!id) throw new Error(t('Nothing playing', 'Nada sonando'));
      const r = await api('/next', { videoId: id, playlistId: 'RDAMVM' + id, isAudioOnly: true });
      const l = (findNodes(r, 'playlistPanelRenderer')[0] || {}).contents || [];
      const fresh = l.filter(x => idOf(x) && idOf(x) !== id);
      if (!fresh.length) throw new Error(t('No radio for this song', 'Sin radio para esta cancion'));
      if ((mp().getVideoData() || {}).video_id !== id) throw new Error(t('The song changed', 'La cancion cambio'));
      const i = Q().items.findIndex(x => idOf(x) === id);
      if (i < 0) return this.playSong(id);
      for (let k = Q().items.length - 1; k >= 0; k--) if (k !== i) st.dispatch({ type: 'REMOVE_ITEM', payload: k });
      st.dispatch({ type: 'ADD_ITEMS', payload: { nextQueueItemId: Q().nextQueueItemId, index: 1, items: fresh, shuffleEnabled: false, shouldAssignIds: true } });
      return true;
    },
    // Playlists you can add to. "dur" is an x when it is known to contain the song already.
    async targets(id) {
      const r = await api('/playlist/get_add_to_playlist', { videoIds: [id] });
      const liked = (mp().getVideoData() || {}).video_id === id && this.state().liked;
      const tx = x => textOf(x) || (x && x.simpleText) || '';
      return findNodes(r, 'playlistAddToOptionRenderer').map(p => ({
        id: p.playlistId, title: tx(p.title), artist: tx(p.shortBylineText), img: thumbnailOf(p.thumbnailRenderer || p.thumbnail),
        dur: p.playlistId === 'LM' ? (liked ? 'x' : '') : p.containsSelectedVideos === 'ALL' ? 'x' : ''
      }));
    },
    async addTo(listId, id) {
      if (listId === 'LM') { // this is the liked songs list
        if ((mp().getVideoData() || {}).video_id !== id) { await api('/like/like', { target: { videoId: id } }); return 'ok'; }
        return this.state().liked ? 'already' : (this.toggleLike(), 'ok');
      }
      const r = await api('/browse/edit_playlist', { playlistId: listId, actions: [{ action: 'ACTION_ADD_VIDEO', addedVideoId: id, dedupeOption: 'DEDUPE_OPTION_CHECK' }] });
      if (r && r.status === 'STATUS_SUCCEEDED') return 'ok';
      if (findNodes(r, 'confirmDialogRenderer').length || JSON.stringify(r || '').includes('DEDUPE')) return 'already';
      throw new Error(t('YouTube did not add it', 'YouTube no la agrego'));
    },
    async createPlaylist(title, id) {
      const r = await api('/playlist/create', { title: title, privacyStatus: 'PRIVATE', videoIds: [id] });
      if (!r || !r.playlistId) throw new Error(t('YouTube did not create it', 'YouTube no la creo'));
      return r.playlistId;
    },
    // What is needed to continue later in a new browser. Long queues keep the part around the current song.
    snapshot() {
      const q = store().getState().queue, i = currentIndex(), from = Math.max(0, i - 50);
      return { id: (mp().getVideoData() || {}).video_id || '', t: Math.floor(mp().getCurrentTime() || 0), repeat: q.repeatMode || 'NONE', index: i - from,
        ids: q.items.slice(from, i + 150).map(idOf).filter(Boolean) };
    },
    // Loads a snapshot, paused and without a sound.
    async restore(s) {
      if (!s.id) return true;
      const p = mp(), st = store(), Q = () => st.getState().queue, pause = ms => new Promise(r => setTimeout(r, ms)), wasMuted = p.isMuted();
      p.mute();
      try {
        $('ytmusic-app').dispatchEvent(new CustomEvent('yt-navigate', { bubbles: true, composed: true, detail: { endpoint: { watchEndpoint: { videoId: s.id, startTimeSeconds: s.t } } } }));
        for (let i = 0; i < 80 && !((p.getVideoData() || {}).video_id === s.id && Q().items.some(x => idOf(x) === s.id) && !$('video').paused); i++) await pause(100);
        if ((p.getVideoData() || {}).video_id !== s.id) throw new Error(t('Could not resume the song', 'No se pudo retomar la cancion'));
        p.pauseVideo();
        const before = s.ids.slice(0, s.index), after = s.ids.slice(s.index + 1);
        const load = async ids => ids.length ? ((await api('/music/get_queue', { videoIds: ids })).queueDatas || []).map(x => x.content).filter(Boolean) : [];
        const [a, b] = await Promise.all([load(before), load(after)]);
        const add = (items, index) => items.length && st.dispatch({ type: 'ADD_ITEMS', payload: { nextQueueItemId: Q().nextQueueItemId, index, items, shuffleEnabled: false, shouldAssignIds: true } });
        const now = Q().items.findIndex(x => idOf(x) === s.id);
        for (let k = Q().items.length - 1; k >= 0; k--) if (k !== now) st.dispatch({ type: 'REMOVE_ITEM', payload: k });
        add(b, 1); add(a, 0);
        for (let i = 0; i < 3 && (Q().repeatMode || 'NONE') !== s.repeat; i++) { this.toggleRepeat(); await pause(100); }
      } finally {
        p.pauseVideo();
        if (!wasMuted) p.unMute();
      }
      return true;
    },
    stop() { mp().pauseVideo(); return true; },
    seek(s) { const p = mp(); p.seekTo(Math.max(0, Math.min(p.getDuration() - 1, s)), true); return true; },
    queue() {
      return store().getState().queue.items.map(x => {
        const r = x.playlistPanelVideoRenderer || findNodes(x, 'playlistPanelVideoRenderer')[0] || {};
        return { id: r.videoId || '', title: textOf(r.title), artist: textOf(r.shortBylineText || r.longBylineText).split(' • ')[0], dur: textOf(r.lengthText), img: thumbnailOf(r.thumbnail) };
      });
    },
    playSong(id, listId) {
      $('ytmusic-app').dispatchEvent(new CustomEvent('yt-navigate', {
        bubbles: true, composed: true,
        detail: { endpoint: { watchEndpoint: { videoId: id, playlistId: listId || 'RDAMVM' + id } } }
      }));
      return true;
    },
    async playNext(id) {
      const st = store(), q = st.getState().queue;
      const r = await api('/music/get_queue', { queueContextParams: q.queueContextParams, queueInsertPosition: 'INSERT_AFTER_CURRENT_VIDEO', videoIds: [id] });
      const items = (r.queueDatas || []).map(x => x.content).filter(Boolean);
      if (!items.length) throw new Error(t('Could not add it', 'No se pudo agregar'));
      st.dispatch({ type: 'ADD_ITEMS', payload: { nextQueueItemId: q.nextQueueItemId, index: currentIndex() + 1, items, shuffleEnabled: false, shouldAssignIds: true } });
      return true;
    },
    jumpTo(i, id) {
      store().dispatch({ type: 'SET_INDEX', payload: findInQueue(i, id) });
      return true;
    },
    // Removing the song that is playing moves on to the next one.
    remove(i, id) {
      const st = store();
      i = findInQueue(i, id);
      if (i === currentIndex()) {
        if (i + 1 >= st.getState().queue.items.length) throw new Error(t('It is playing and nothing comes after it', 'Esta sonando y no hay otra despues'));
        st.dispatch({ type: 'SET_INDEX', payload: i + 1 });
      }
      st.dispatch({ type: 'REMOVE_ITEM', payload: i });
      return true;
    },
    move(from, to, id) {
      const st = store(), i = findInQueue(from, id), last = st.getState().queue.items.length - 1;
      to = Math.max(0, Math.min(last, to + i - from));
      if (to !== i) st.dispatch({ type: 'MOVE_ITEM', payload: { fromIndex: i, toIndex: to } });
      return true;
    },
    // "Loading" (3) is not enough to know it is playing: if paused while starting, it stays in 3 but stopped.
    togglePause() {
      const v = $('video');
      return this.setPlaying(!(this.state().playing || (mp().getPlayerState() === 3 && v && !v.paused)));
    },
    async setPlaying(wanted) {
      const p = mp(), v = $('video');
      if (!wanted) { p.pauseVideo(); return true; }
      p.playVideo();
      await new Promise(r => setTimeout(r, 120));
      if (v && v.paused && p.getPlayerState() === 3) await Promise.race([v.play().catch(() => {}), new Promise(r => setTimeout(r, 600))]);
      return true;
    },
    next() { mp().nextVideo(); return true; },
    previous() { mp().previousVideo(); return true; },
    seekBy(s) { const p = mp(); p.seekTo(Math.max(0, Math.min(p.getDuration() - 1, p.getCurrentTime() + s)), true); return true; },
    volume(v) { mp().setVolume(v); return true; },
    shuffle() { control('.shuffle', b => b[0]).click(); return true; },
    toggleRepeat() { control('.repeat', b => b[b.length - 1]).click(); return true; },
    toggleLike() { control('ytmusic-like-button-renderer #button-shape-like', likeButton).click(); return true; }
  };
})(); true
