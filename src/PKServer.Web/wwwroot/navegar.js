// Trocar de caixa sem recarregar a página, deslizar o dedo, atualizar ao voltar e mostrar que o app está trabalhando.
// Sem este arquivo, tudo segue funcionando pelos links.
(() => {
  // Só o miolo muda, e a rolagem fica onde está. Cada caixa vista não vira mais um "voltar".
  let turning = false;
  const turn = async (link, label) => {
    if (turning) return;
    turning = true;
    const main = document.querySelector('main');
    main.setAttribute('aria-busy', 'true');
    try {
      const answer = await fetch(link.href, { headers: { Accept: 'text/html' } });
      const next = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('main');
      if (!answer.ok || !next) throw new Error('página inesperada');
      const [x, y] = [scrollX, scrollY];
      main.replaceChildren(...next.childNodes);
      history.replaceState(null, '', link.href);
      scrollTo({ left: x, top: y, behavior: 'instant' });
      const same = label.place >= 0 ? document.querySelectorAll('.boxhead')[label.place]?.querySelector(`[aria-label="${label.text}"]`) : null;
      same?.focus({ preventScroll: true });
      main.removeAttribute('aria-busy');
    } catch { location.href = link.href; }
    finally { turning = false; }
  };
  document.addEventListener('click', e => {
    const link = e.target.closest?.('.boxhead a, nav.boxes a');
    if (!link || e.defaultPrevented || e.button || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    const head = link.closest('.boxhead');
    turn(link, { place: head ? [...document.querySelectorAll('.boxhead')].indexOf(head) : -1, text: link.getAttribute('aria-label') });
  });

  // No app salvo na Tela de Início do iPhone, baixar um arquivo trocaria a página inteira por ele, sem botão de voltar. Em outra janela, o iOS mostra uma folha que fecha.
  if (navigator.standalone) document.addEventListener('click', e => {
    const link = e.target.closest?.('a[href]');
    if (link && (/(\/arquivo|\.zip)$/.test(link.pathname) || /^\/save\/[0-9a-f]+\/(pokemon|showdown)$/.test(link.pathname))) { link.target = '_blank'; link.rel = 'noopener'; }
  }, true);

  // Deslizar na caixa passa para a vizinha. Na beirada da tela o gesto é do iPhone, que volta a página.
  let start = null;
  document.addEventListener('touchstart', e => {
    const box = e.touches.length === 1 && e.target.closest?.('.box');
    const { clientX: x, clientY: y } = e.touches[0];
    start = box && box.querySelector('.boxhead') && !e.target.closest('.sheet, input:not([type=checkbox]), select') && x > 28 && x < innerWidth - 28 ? { box, x, y, at: e.timeStamp } : null;
  }, { passive: true });
  document.addEventListener('touchend', e => {
    if (!start) return;
    const { clientX, clientY } = e.changedTouches[0];
    const [dx, dy, { box, at }] = [clientX - start.x, clientY - start.y, start];
    start = null;
    if (Math.abs(dx) < 60 || Math.abs(dx) < 2 * Math.abs(dy) || e.timeStamp - at > 700) return;
    const arrows = box.querySelectorAll('.boxhead > a, .boxhead > button');
    arrows[dx > 0 ? 0 : arrows.length - 1]?.click();
  }, { passive: true });
  document.addEventListener('touchcancel', () => { start = null; });

  // O app salvo na Tela de Início fica aberto por dias. Ao voltar, mostra os saves de agora, se nada estava pela metade.
  let left = 0;
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) { left = Date.now(); return; }
    const calm = /^\/(save\/[0-9a-f]+)?$/.test(location.pathname) && !document.querySelector('[popover]:popover-open, main input:checked');
    if (left && Date.now() - left > 60000 && calm) location.reload();
  });

  // Gravar e checar podem levar segundos: o botão avisa, e um segundo toque não repete.
  document.addEventListener('submit', e => {
    if (e.defaultPrevented) return;
    if (e.target.dataset.sent) { e.preventDefault(); return; }
    // Um download não troca de página, e o botão ficaria preso.
    setTimeout(() => { delete e.target.dataset.sent; e.submitter?.classList.remove('busy'); }, 60000);
    e.target.dataset.sent = '1';
    e.submitter?.classList.add('busy');
  });
  addEventListener('pageshow', () => {
    for (const form of document.querySelectorAll('[data-sent]')) delete form.dataset.sent;
    for (const button of document.querySelectorAll('.busy')) button.classList.remove('busy');
  });
})();
