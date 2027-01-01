// Dois confortos dos formulários: os botões dos IVs e EVs e a ordem das espécies. Sem este arquivo, os campos seguem funcionando.
(() => {
  for (const six of document.querySelectorAll('[data-total]')) {
    const [total, fields] = [Number(six.dataset.total), [...six.querySelectorAll('input')]];
    const line = document.createElement('p');
    line.className = 'sum';
    const [clear, sum] = [document.createElement('button'), document.createElement('span')];
    clear.type = 'button';
    clear.className = 'order';
    clear.textContent = six.dataset.zerar;
    clear.addEventListener('click', () => { for (const f of fields) f.value = 0; show(); });
    line.append(clear, sum);
    six.after(line);
    // Acima de 252 o jogo guarda, mas não conta: dois no máximo e 6 de sobra.
    const top = field => Math.min(252, Number(field.max));
    const used = () => fields.reduce((all, f) => all + (Number(f.value) || 0), 0);
    const show = () => {
      sum.textContent = `${used()} / ${total}`;
      sum.classList.toggle('warn', used() > total);
      for (const f of fields) f.closest('.withmax').querySelector('button').setAttribute('aria-pressed', Number(f.value) >= top(f));
    };
    for (const field of fields) {
      const button = field.closest('.withmax').querySelector('button');
      button.hidden = false;
      // Tocar de novo zera. O terceiro recebe só o que resta: 252, 252 e 6.
      button.addEventListener('click', () => {
        const now = Number(field.value) || 0;
        const room = Math.max(0, Math.min(top(field), total - (used() - now)));
        field.value = now === room ? 0 : room;
        show();
      });
      field.addEventListener('input', show);
    }
    show();
  }
  for (const button of document.querySelectorAll('[data-todos]')) {
    button.hidden = false;
    button.addEventListener('click', () => { for (const f of button.closest('fieldset').querySelectorAll('input[type=number]')) f.value = f.max; });
  }

  for (const button of document.querySelectorAll('[data-pp]')) {
    button.hidden = false;
    button.addEventListener('click', () => { for (const move of button.closest('form').querySelectorAll('.move')) if (move.querySelector('[name=golpe]').value !== '0') move.querySelector('[name=ppup]').value = '3'; });
  }

  // As partes da edição ficam como a pessoa deixou. Um campo com erro em uma parte fechada a abre, senão o navegador não teria onde avisar.
  for (const part of document.querySelectorAll('[data-parte]')) {
    const name = `parte-${part.dataset.parte}`;
    try { const kept = localStorage.getItem(name); if (kept) part.open = kept === '1'; } catch { /* Fica como veio. */ }
    part.addEventListener('toggle', () => { try { localStorage.setItem(name, part.open ? '1' : '0'); } catch { /* Vale só nesta página. */ } });
  }
  document.addEventListener('invalid', e => { for (let up = e.target.closest('details'); up; up = up.parentElement.closest('details')) up.open = true; }, true);

  // Mudou e não gravou: avisa, e pergunta antes de qualquer botão ou link que descartaria a edição.
  const edit = document.getElementById('edicao'), ask = document.getElementById('perder');
  if (edit && ask?.showPopover) {
    const state = () => new URLSearchParams([...new FormData(edit)].filter(([, v]) => typeof v === 'string')).toString();
    const [first, line] = [state(), edit.querySelector('.unsaved')];
    let go = null, free = false;
    const dirty = () => !free && state() !== first;
    const look = () => { line.hidden = !dirty(); };
    for (const type of ['input', 'change', 'click']) edit.addEventListener(type, () => setTimeout(look));
    addEventListener('pageshow', () => { free = false; look(); });
    const stop = (e, next) => { e.preventDefault(); e.stopImmediatePropagation(); go = next; ask.showPopover(); };
    document.addEventListener('submit', e => {
      if (e.target === edit) { free = true; return; }
      if (dirty()) stop(e, () => e.target.requestSubmit(e.submitter));
    }, true);
    document.addEventListener('click', e => {
      const link = e.target.closest?.('a[href]');
      if (link && !link.target && dirty()) stop(e, () => { location.href = link.href; });
    }, true);
    ask.querySelector('[data-gravar]').addEventListener('click', () => { ask.hidePopover(); edit.requestSubmit(edit.querySelector('.bar .action')); });
    ask.querySelector('[data-seguir]').addEventListener('click', () => { ask.hidePopover(); free = true; go?.(); });
  }

  const key = 'ordem-especies';
  const read = () => { try { return localStorage.getItem(key); } catch { return null; } };
  const save = value => { try { localStorage.setItem(key, value); } catch { /* A escolha vale só nesta página. */ } };
  for (const button of document.querySelectorAll('[data-ordem]')) {
    const select = document.getElementById(button.dataset.ordem);
    const mons = [...select.options].map(option => ({ option, id: Number(option.value), name: option.textContent.trim().replace(/^\d+ /, '') }));
    const sort = az => {
      const chosen = select.value;
      mons.sort((a, b) => az ? a.name.localeCompare(b.name) : a.id - b.id);
      for (const { option, id, name } of mons) option.textContent = az ? name : `${String(id).padStart(3, '0')} ${name}`;
      select.append(...mons.map(m => m.option));
      select.value = chosen;
      button.textContent = az ? button.dataset.az : button.dataset.dex;
    };
    let az = read() === 'az';
    button.hidden = false;
    button.addEventListener('click', () => { az = !az; save(az ? 'az' : 'dex'); sort(az); });
    sort(az);
  }
})();
