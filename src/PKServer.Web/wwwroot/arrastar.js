// Arrastar um Pokémon até outra vaga: com o mouse, ou segurando o dedo nele. Só abre a página de mover, que mostra a prévia e pergunta se é mover ou copiar.
// Parar em cima de uma seta vira a caixa; no nome da caixa, abre o mapa; em uma caixa do mapa, abre a caixa. Soltar no mapa usa a primeira vaga livre dela.
// Sem este arquivo, tudo segue funcionando pelos botões.
(() => {
  const HOLD = 320, WAIT = 550, AGAIN = 900;
  let mon = null, ghost = null, over = null, x = 0, y = 0, frame = 0, dragged = false;
  let hold = 0, hot = null, since = 0, wait = WAIT;

  const under = selector => document.elementFromPoint(x, y)?.closest(selector) ?? null;
  const target = () => {
    const cell = under('[data-em]');
    return cell && cell !== mon.cell && cell.closest('[data-de]') ? cell : null;
  };
  // Um popover fica acima de tudo; o Pokémon arrastado também precisa ser um, e o último a abrir.
  const raise = () => {
    if (!ghost.showPopover) return;
    if (ghost.matches(':popover-open')) ghost.hidePopover();
    ghost.showPopover();
  };
  const dwell = () => {
    const spot = under('.boxhead a, .boxhead .name, .plan a');
    if (spot !== hot) { hot?.classList.remove('hot'); spot?.classList.add('hot'); [hot, since, wait] = [spot, performance.now(), WAIT]; return; }
    if (!hot || performance.now() - since < wait) return;
    [since, wait] = [performance.now(), AGAIN];
    if (hot.matches('.name')) {
      const map = document.getElementById(hot.getAttribute('popovertarget'));
      if (map && !map.matches(':popover-open')) { map.showPopover(); raise(); }
    } else hot.click();
  };
  const follow = () => {
    frame = 0;
    if (!ghost) return;
    ghost.style.left = `${x}px`;
    ghost.style.top = `${y}px`;
    const cell = target();
    if (cell !== over) { over?.classList.remove('drop'); cell?.classList.add('drop'); over = cell; }
    dwell();
    // Perto da borda, a página anda junto; dentro do mapa, anda o mapa.
    const step = hot && !hot.matches('.plan a') ? 0 : y < 90 ? -12 : y > innerHeight - 130 ? 12 : 0;
    if (step) (document.querySelector('.map:popover-open') ?? window).scrollBy(0, step);
    frame = requestAnimationFrame(follow);
  };
  const take = (cell, touch) => {
    const grid = cell.closest('[data-de]').dataset;
    mon = { cell, touch, v: cell.dataset.v, de: grid.de, h: grid.h ?? '', tela: grid.tela };
  };
  const lift = () => {
    ghost = (mon.cell.querySelector('img') ?? mon.cell).cloneNode(true);
    ghost.className = 'ghost';
    ghost.setAttribute('popover', 'manual');
    document.body.append(ghost);
    raise();
    document.body.classList.add('dragging');
    mon.cell.classList.add('lifted');
    dragged = true;
    frame ||= requestAnimationFrame(follow);
  };
  const stop = () => {
    clearTimeout(hold);
    cancelAnimationFrame(frame);
    ghost?.remove();
    over?.classList.remove('drop');
    hot?.classList.remove('hot');
    mon?.cell.classList.remove('lifted');
    document.body.classList.remove('dragging');
    mon = ghost = over = hot = null;
    frame = 0;
  };
  const drop = () => {
    const [from, cell] = [mon, ghost && target()];
    stop();
    if (!cell) { for (const map of document.querySelectorAll('.map:popover-open')) map.hidePopover(); return; }
    const end = cell.closest('[data-de]').dataset;
    const ask = new URLSearchParams({ de: from.de, h: from.h, v: from.v, para: end.de, em: cell.dataset.em });
    const screen = end.tela || from.tela;
    if (screen) ask.set('tela', screen);
    location.href = `/mover?${ask}`;
  };

  // Mouse.
  document.addEventListener('dragstart', e => { if (e.target.closest?.('[data-em]')) e.preventDefault(); });
  document.addEventListener('pointerdown', e => {
    dragged = false;
    if (e.pointerType !== 'mouse' || e.button !== 0) return;
    const cell = e.target.closest('[data-v]');
    if (cell) { take(cell, false); [x, y] = [e.clientX, e.clientY]; }
  });
  document.addEventListener('pointermove', e => {
    if (!mon || mon.touch) return;
    if (!ghost && Math.hypot(e.clientX - x, e.clientY - y) < 7) return;
    [x, y] = [e.clientX, e.clientY];
    if (!ghost) lift();
  });
  document.addEventListener('pointerup', () => { if (mon && !mon.touch) drop(); });
  document.addEventListener('pointercancel', () => { if (mon && !mon.touch) stop(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') stop(); });

  // Dedo: segurar levanta; mexer antes disso é rolar a página. Os avisos vão na própria vaga, porque ela sai da página quando a caixa vira.
  const move = e => {
    if (!mon?.touch) return;
    const { clientX, clientY } = e.touches[0];
    if (!ghost) { if (Math.hypot(clientX - x, clientY - y) > 10) stop(); return; }
    e.preventDefault();
    [x, y] = [clientX, clientY];
  };
  const end = e => {
    if (!mon?.touch) return;
    if (!ghost) { stop(); return; }
    e.preventDefault();
    e.stopPropagation();
    if (e.type === 'touchcancel') stop(); else drop();
  };
  document.addEventListener('touchmove', move, { passive: false });
  document.addEventListener('touchstart', e => {
    if (mon) stop();
    const cell = e.touches.length === 1 && e.target.closest?.('[data-v]');
    if (!cell) return;
    take(cell, true);
    [x, y] = [e.touches[0].clientX, e.touches[0].clientY];
    hold = setTimeout(() => { if (mon) { lift(); navigator.vibrate?.(12); } }, HOLD);
    const [signal, spot] = [new AbortController(), e.target];
    spot.addEventListener('touchmove', move, { passive: false, signal: signal.signal });
    for (const type of ['touchend', 'touchcancel']) spot.addEventListener(type, last => { signal.abort(); end(last); }, { signal: signal.signal });
  }, { passive: true });
  document.addEventListener('contextmenu', e => { if (mon?.touch) e.preventDefault(); });

  // Soltar também conta como clique, e abriria o detalhe. Os cliques daqui, nas setas e no mapa, passam.
  document.addEventListener('click', e => { if (dragged && e.isTrusted) { dragged = false; e.preventDefault(); e.stopPropagation(); } }, true);
})();
