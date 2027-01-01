// Marcar vários de uma vez: com o mouse, é só arrastar; com o dedo, segurar e arrastar. O primeiro decide se é para marcar ou desmarcar.
// Sem este arquivo, cada Pokémon se marca com um toque.
(() => {
  let first = null, on = false, painting = false, touch = false, x = 0, y = 0, hold = 0, skip = false;
  const tally = form => {
    const button = form?.querySelector('.bar .action');
    if (!button) return;
    button.dataset.label ??= button.textContent;
    const count = form.querySelectorAll('input[name=v][type=hidden], input[name=v]:checked').length;
    button.textContent = count ? `${button.dataset.label} (${count})` : button.dataset.label;
  };
  const paint = (px, py) => {
    const box = document.elementFromPoint(px, py)?.closest('.pick')?.querySelector('input');
    if (box && box.checked !== on) { box.checked = on; tally(box.form); }
  };
  // O dedo pula de um ponto a outro; os do meio também contam.
  const sweep = (nx, ny) => {
    const [sx, sy] = [x, y];
    const steps = Math.max(1, Math.ceil(Math.hypot(nx - sx, ny - sy) / 12));
    for (let i = 1; i <= steps; i++) paint(sx + (nx - sx) * i / steps, sy + (ny - sy) * i / steps);
    [x, y] = [nx, ny];
  };
  const begin = () => { painting = true; on = !first.checked; document.body.classList.add('painting'); paint(x, y); };
  const end = () => { clearTimeout(hold); first = null; painting = false; document.body.classList.remove('painting'); };

  document.addEventListener('pointerdown', e => {
    skip = false;
    if (e.pointerType !== 'mouse' || e.button) return;
    first = e.target.closest?.('.pick')?.querySelector('input') ?? null;
    [touch, x, y] = [false, e.clientX, e.clientY];
  });
  document.addEventListener('pointermove', e => {
    if (!first || touch) return;
    if (!painting) { if (Math.hypot(e.clientX - x, e.clientY - y) < 7) return; begin(); }
    sweep(e.clientX, e.clientY);
  });
  document.addEventListener('pointerup', () => { if (!touch) { skip = painting; end(); } });
  document.addEventListener('dragstart', e => { if (e.target.closest?.('.pick')) e.preventDefault(); });

  document.addEventListener('touchstart', e => {
    end();
    first = e.touches.length === 1 ? e.target.closest?.('.pick')?.querySelector('input') ?? null : null;
    if (!first) return;
    [touch, x, y] = [true, e.touches[0].clientX, e.touches[0].clientY];
    hold = setTimeout(() => { begin(); navigator.vibrate?.(12); }, 280);
  }, { passive: true });
  document.addEventListener('touchmove', e => {
    if (!first || !touch) return;
    const { clientX, clientY } = e.touches[0];
    if (!painting) { if (Math.hypot(clientX - x, clientY - y) > 10) end(); return; }
    e.preventDefault();
    sweep(clientX, clientY);
  }, { passive: false });
  // Antes do gesto de virar a caixa, que senão veria aqui um deslize.
  for (const type of ['touchend', 'touchcancel']) document.addEventListener(type, e => {
    if (painting && touch) { e.preventDefault(); e.stopImmediatePropagation(); }
    end();
  }, { capture: true, passive: false });
  document.addEventListener('contextmenu', e => { if (first && touch) e.preventDefault(); });
  // Soltar o mouse conta como clique e desfaria a última marca.
  document.addEventListener('click', e => { if (skip && e.isTrusted) { skip = false; if (e.target.closest?.('.pick')) e.preventDefault(); } }, true);

  document.addEventListener('change', e => { if (e.target.name === 'v') tally(e.target.form); });
  addEventListener('pageshow', () => { for (const form of new Set([...document.querySelectorAll('.pick input')].map(i => i.form))) tally(form); });
})();
