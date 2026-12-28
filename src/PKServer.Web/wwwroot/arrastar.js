// Arrastar um Pokémon com o mouse até outra vaga. Só abre a página de mover, que mostra a prévia e pergunta se é mover ou copiar.
// Sem este arquivo, ou no celular, tudo segue funcionando pelos botões.
(() => {
  let from = null, ghost = null, over = null, x = 0, y = 0, frame = 0, dragged = false;

  const target = () => {
    const cell = document.elementFromPoint(x, y)?.closest('[data-em]');
    return cell && cell !== from ? cell : null;
  };
  const follow = () => {
    frame = 0;
    if (!ghost) return;
    ghost.style.left = `${x}px`;
    ghost.style.top = `${y}px`;
    const cell = target();
    if (cell !== over) { over?.classList.remove('drop'); cell?.classList.add('drop'); over = cell; }
    // Perto da borda, a página anda junto.
    const step = y < 70 ? -14 : y > innerHeight - 110 ? 14 : 0;
    if (step) { scrollBy(0, step); frame = requestAnimationFrame(follow); }
  };
  const stop = () => {
    ghost?.remove();
    over?.classList.remove('drop');
    from?.classList.remove('lifted');
    document.body.classList.remove('dragging');
    from = ghost = over = null;
  };

  document.addEventListener('dragstart', e => { if (e.target.closest?.('[data-em]')) e.preventDefault(); });
  document.addEventListener('pointerdown', e => {
    dragged = false;
    if (e.pointerType !== 'mouse' || e.button !== 0) return;
    const cell = e.target.closest('[data-v]');
    if (cell) [from, x, y] = [cell, e.clientX, e.clientY];
  });
  document.addEventListener('pointermove', e => {
    if (!from) return;
    if (!ghost) {
      if (Math.hypot(e.clientX - x, e.clientY - y) < 7) return;
      ghost = (from.querySelector('img') ?? from).cloneNode(true);
      ghost.className = 'ghost';
      document.body.append(ghost);
      document.body.classList.add('dragging');
      from.classList.add('lifted');
      dragged = true;
    }
    [x, y] = [e.clientX, e.clientY];
    frame ||= requestAnimationFrame(follow);
  });
  document.addEventListener('pointerup', () => {
    if (!from) return;
    const [mon, cell] = [from, ghost && target()];
    stop();
    if (!cell) return;
    const [source, end] = [mon.closest('[data-de]').dataset, cell.closest('[data-de]').dataset];
    const ask = new URLSearchParams({ de: source.de, h: source.h ?? '', v: mon.dataset.v, para: end.de, em: cell.dataset.em });
    const screen = mon.closest('[data-tela]')?.dataset.tela;
    if (screen) ask.set('tela', screen);
    location.href = `/mover?${ask}`;
  });
  document.addEventListener('pointercancel', stop);
  document.addEventListener('keydown', e => { if (e.key === 'Escape') stop(); });
  // Soltar também conta como clique, e abriria o detalhe.
  document.addEventListener('click', e => { if (dragged) { dragged = false; e.preventDefault(); e.stopPropagation(); } }, true);
})();
