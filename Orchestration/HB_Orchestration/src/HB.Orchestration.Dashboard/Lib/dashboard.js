// 대시보드 공용: 실시간 새로고침(본문만 바꿔 끼움) · 오른쪽 서랍 · 접은 상태 기억.
(() => {
  'use strict';
  const store = {
    get(key) { try { return localStorage.getItem(key); } catch { return null; } },
    set(key, value) { try { localStorage.setItem(key, value); } catch { /* 저장소가 막힌 창 */ } },
  };

  // ── 접은 상태: details[data-keep]은 다음에 열어도 그대로 ──
  function restoreFolds(root) {
    for (const d of root.querySelectorAll('details[data-keep]')) {
      const saved = store.get('hb-fold:' + d.dataset.keep);
      if (saved !== null) d.open = saved === '1';
    }
  }
  document.addEventListener('toggle', (e) => {
    const d = e.target;
    if (d instanceof HTMLDetailsElement && d.dataset.keep && d.isConnected) store.set('hb-fold:' + d.dataset.keep, d.open ? '1' : '0');
  }, true);

  // ── 오른쪽 서랍: a[data-drawer]의 주소에서 조각을 받아 보인다. 새 탭 열기 · 스크립트가 없을 때는 href의 화면이 열린다 ──
  const drawer = document.getElementById('drawer');
  const drawerBody = document.getElementById('drawer-body');
  const drawerTitle = document.getElementById('drawer-title');
  const drawerFull = document.getElementById('drawer-full');
  let opened = null; // 지금 서랍에 있는 링크의 열쇠
  let request = 0;

  // 여러 줄이 같은 조각을 열 수 있으면 (한 실행의 판정 여럿) 줄마다 data-drawer-key를 둔다
  const keyOf = (a) => a.dataset.drawerKey || a.dataset.drawer;
  const linkOf = (key) => [...document.querySelectorAll('a[data-drawer]')].find((a) => keyOf(a) === key);

  function markSelected() {
    for (const el of document.querySelectorAll('.sel')) el.classList.remove('sel');
    if (opened) linkOf(opened)?.closest('[data-row]')?.classList.add('sel');
  }

  async function openDrawer(link) {
    const url = link.dataset.drawer;
    const mine = ++request;
    let html;
    try {
      const res = await fetch(url, { headers: { Accept: 'text/html' } });
      if (!res.ok) throw new Error(String(res.status));
      html = await res.text();
    } catch {
      if (mine === request) location.href = link.href; // 조각을 못 받으면 그 화면으로 간다
      return;
    }
    if (mine !== request) return; // 그 사이 다른 줄을 눌렀다
    opened = keyOf(link);
    drawerBody.innerHTML = html;
    drawerBody.scrollTop = 0;
    drawerTitle.textContent = link.dataset.drawerTitle || '상세';
    drawerFull.href = link.href;
    drawer.hidden = false;
    document.body.classList.add('with-drawer');
    markSelected();
    // 받는 사이 글자를 넣기 시작했으면 초점을 빼앗지 않는다
    if (!document.activeElement?.matches('input, select, textarea')) drawerTitle.focus({ preventScroll: true });
  }

  function closeDrawer() {
    request++; // 아직 받는 중인 것도 그만둔다
    if (drawer.hidden) return;
    const back = opened && linkOf(opened);
    opened = null;
    drawer.hidden = true;
    drawerBody.replaceChildren();
    document.body.classList.remove('with-drawer');
    markSelected();
    back?.focus({ preventScroll: true });
  }

  document.addEventListener('click', (e) => {
    if (e.defaultPrevented || !(e.target instanceof Element)) return;
    const link = e.target.closest('a[data-drawer]');
    if (link && e.button === 0 && !e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey) {
      e.preventDefault();
      openDrawer(link);
      return;
    }
    if (e.target.closest('#drawer-close')) { closeDrawer(); return; }
    const all = e.target.closest('[data-fold-all]');
    if (all) {
      const items = [...document.querySelectorAll(all.dataset.foldAll)].filter((d) => drawer.contains(d) === drawer.contains(all));
      const open = items.some((d) => !d.open);
      for (const d of items) d.open = open;
      all.textContent = open ? '모두 접기' : '모두 펼치기';
      return;
    }
    // 줄 안의 도움말(title) 자리는 줄 링크 위에 있다 — 거기를 눌러도 줄이 열린다
    const row = e.target.closest('.feed > li');
    if (row && !e.target.closest('a, button, summary') && getSelection().isCollapsed) { row.querySelector('a.t')?.click(); return; }
    // 경로 정보: 바깥을 누르면 닫는다
    for (const d of document.querySelectorAll('details.paths[open]')) if (!d.contains(e.target)) d.open = false;
  });

  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Escape' || e.defaultPrevented) return;
    const paths = document.querySelector('details.paths[open]');
    if (paths) { paths.open = false; paths.querySelector('summary').focus(); return; }
    closeDrawer();
  });

  // ── 활성 방 카드: 차례(기억한다)와 '더 보기' ──
  let allCards = false;
  function arrangeCards() {
    const box = document.getElementById('ctx-cards');
    if (!box) return;
    const by = store.get('hb-ctx-sort') === 'at' ? 'at' : 'fill';
    box.append(...[...box.children].sort((a, b) => b.dataset[by] - a.dataset[by]));
    for (const b of document.querySelectorAll('[data-ctx-sort]')) {
      b.classList.toggle('on', b.dataset.ctxSort === by);
      b.setAttribute('aria-pressed', String(b.dataset.ctxSort === by));
    }
    const more = document.getElementById('ctx-more');
    if (!more) return;
    box.classList.toggle('short', !allCards);
    more.hidden = false;
    more.textContent = allCards ? '여섯 개만 보기' : `${more.dataset.rest}개 더 보기`;
  }
  document.addEventListener('click', (e) => {
    if (!(e.target instanceof Element)) return;
    const sort = e.target.closest('[data-ctx-sort]');
    if (sort) store.set('hb-ctx-sort', sort.dataset.ctxSort);
    else if (e.target.closest('#ctx-more')) allCards = !allCards;
    else return;
    arrangeCards();
  });

  // ── 실시간: 10초마다 같은 주소를 다시 받아 본문(#live)과 탭 숫자만 바꾼다 ──
  const chip = document.getElementById('live-chip');
  if (chip) {
    const EVERY = 10_000;
    // 예전 주소 ?Live=true도 켠 것으로 받는다
    if (new URLSearchParams(location.search).get('Live') === 'true') {
      store.set('hb-live', '1');
      const url = new URL(location.href);
      url.searchParams.delete('Live');
      history.replaceState(null, '', url);
    }
    let on = store.get('hb-live') === '1';
    let busy = false;

    const show = () => {
      chip.setAttribute('aria-pressed', String(on));
      chip.textContent = on ? '실시간 10초' : '실시간 꺼짐';
    };
    const typing = (root) => {
      const a = document.activeElement;
      return (a && root.contains(a) && a.matches('input, select, textarea'))
        || [...root.querySelectorAll('input[type=search]')].some((i) => i.value !== i.defaultValue); // 넣고 아직 찾지 않은 글자
    };
    const focusKey = (el) => el.dataset.drawerKey || el.dataset.drawer || el.getAttribute('href') || el.id
      || (el.matches('summary') && (el.parentElement.dataset.keep || el.parentElement.dataset.key)) || null;
    const sameKey = (root, key) => [...root.querySelectorAll('a, button, summary')].filter((el) => focusKey(el) === key);
    const selecting = (root) => { const s = getSelection(); return !s.isCollapsed && root.contains(s.anchorNode); }; // 복사하려고 고르는 중

    async function refresh() {
      const live = document.getElementById('live');
      if (!on || busy || document.hidden || !live) return;
      if (typing(live)) { chip.textContent = '실시간 멈춤 · 입력 중'; return; }
      show();
      if (selecting(live)) return;
      busy = true;
      try {
        const res = await fetch(location.href, { headers: { Accept: 'text/html' } });
        if (!res.ok) return;
        const page = new DOMParser().parseFromString(await res.text(), 'text/html');
        const next = page.getElementById('live');
        if (!on || !next || typing(live) || selecting(live)) return; // 받는 사이 껐거나 글자를 넣기 시작했다
        const active = document.activeElement;
        const key = active && live.contains(active) ? focusKey(active) : null;
        const nth = key ? sameKey(live, key).indexOf(active) : -1; // 같은 링크가 여러 줄에 있을 수 있다
        const scrolled = [...live.querySelectorAll('.table-scroll, .ctx-tabs')].map((el) => el.scrollLeft);
        // 저장하지 않는 접기(더 보기 등)도 펼친 채 둔다
        const open = new Map([...live.querySelectorAll('details[data-key]')].map((d) => [d.dataset.key, d.open]));
        restoreFolds(next);
        for (const d of next.querySelectorAll('details[data-key]')) if (open.has(d.dataset.key)) d.open = open.get(d.dataset.key);
        live.replaceChildren(...next.childNodes);
        arrangeCards();
        [...live.querySelectorAll('.table-scroll, .ctx-tabs')].forEach((el, i) => { if (scrolled[i]) el.scrollLeft = scrolled[i]; });
        for (const b of live.querySelectorAll('[data-fold-all]')) if (![...live.querySelectorAll(b.dataset.foldAll)].some((d) => !d.open)) b.textContent = '모두 접기';
        const nav = page.querySelector('.nav');
        if (nav && !document.querySelector('.nav').contains(document.activeElement)) document.querySelector('.nav').replaceWith(nav);
        markSelected();
        if (key) { const same = sameKey(live, key); (same[nth] ?? same[0])?.focus({ preventScroll: true }); }
        document.dispatchEvent(new Event('hb:refreshed'));
      } catch { /* 서버가 잠깐 없으면 다음 차례에 다시 */ } finally { busy = false; }
    }

    chip.hidden = false;
    show();
    chip.addEventListener('click', () => {
      on = !on;
      store.set('hb-live', on ? '1' : '0');
      show();
      refresh();
    });
    setInterval(refresh, EVERY);
    document.addEventListener('visibilitychange', refresh); // 가려졌다 돌아오면 바로
  }

  restoreFolds(document);
  arrangeCards();
})();
