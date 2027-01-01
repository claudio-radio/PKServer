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

  // Cada lista de golpes vira um botão com tipo e força, que abre a busca. A lista continua lá, e é ela que vai no formulário.
  const sheet = document.getElementById('golpes');
  const lists = document.querySelectorAll('.move select[name=golpe]');
  if (sheet?.showPopover && lists.length) {
    const [ul, find, kind, order, learns, empty] = ['ul', '[data-procura]', 'select[data-tipo]', '[data-por]', 'input[data-aprende]', '[data-vazio]'].map(q => sheet.querySelector(q));
    const plain = text => text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const heads = [...ul.querySelectorAll('.group')];
    const rows = [...ul.querySelectorAll('li[data-id]')].map(li => ({ li, id: li.dataset.id, name: li.querySelector('b').textContent, text: plain(`${li.querySelector('b').textContent} ${li.querySelector('.type')?.textContent ?? ''}`) }));
    const byId = new Map(rows.map(r => [r.id, r]));
    let now = null;
    const show = () => {
      const words = plain(find.value).split(/\s+/).filter(Boolean);
      let any = 0;
      for (const { li, id, text } of rows) {
        const fits = id === '0' ? !words.length && !kind.value : words.every(w => text.includes(w)) && (!kind.value || li.dataset.tipo === kind.value) && (!learns?.checked || li.dataset.aprende || id === now?.value);
        li.hidden = !fits;
        if (fits) any++;
      }
      empty.hidden = any > 0;
      // Cada seção só aparece na ordem de como aprende, e só se tiver algum golpe à vista.
      const seen = new Set(rows.filter(r => !r.li.hidden).map(r => r.li.dataset.de));
      for (const head of heads) head.hidden = !!order.value || !seen.has(head.dataset.grupo);
      for (const jump of sheet.querySelectorAll('[data-ir]')) jump.hidden = !!order.value || !seen.has(jump.dataset.ir);
    };
    const sort = () => {
      const how = { forca: (a, b) => b.li.dataset.forca - a.li.dataset.forca || a.name.localeCompare(b.name), nome: (a, b) => a.name.localeCompare(b.name), '': (a, b) => a.li.dataset.vez - b.li.dataset.vez || a.name.localeCompare(b.name) }[order.value];
      const sorted = rows.filter(r => r.id !== '0').sort(how).map(r => r.li);
      ul.append(...(order.value ? [...heads, ...sorted] : heads.flatMap(h => [h, ...sorted.filter(li => li.dataset.de === h.dataset.grupo)])), ...ul.querySelectorAll('.note'));
      show();
      ul.scrollTop = 0;
    };
    for (const field of [find, kind, learns]) field?.addEventListener('input', () => { show(); ul.scrollTop = 0; });
    order.addEventListener('input', sort);
    for (const jump of sheet.querySelectorAll('[data-ir]')) jump.addEventListener('click', () => heads.find(h => h.dataset.grupo === jump.dataset.ir).scrollIntoView({ block: 'start' }));
    find.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); ul.querySelector('li:not([hidden]):not([data-id="0"]) button')?.click(); } });
    for (const list of lists) {
      const button = document.createElement('button');
      button.type = 'button';
      const paint = () => {
        const row = byId.get(list.value), name = document.createElement('b');
        name.textContent = list.value === '0' ? list.selectedOptions[0].textContent.trim() : row?.name ?? list.selectedOptions[0].textContent.trim();
        const facts = row?.li.querySelector('.facts')?.cloneNode(true), power = row?.li.querySelector('em')?.cloneNode(true);
        button.replaceChildren(name, ...[power, facts].filter(Boolean));
        button.className = 'pickmove';
      };
      button.addEventListener('click', () => {
        now = list;
        find.value = '';
        for (const { li, id } of rows) li.toggleAttribute('aria-current', id === list.value);
        show();
        sheet.showPopover();
        ul.querySelector('[aria-current]')?.scrollIntoView({ block: 'center' });
      });
      list.hidden = true;
      list.after(button);
      list.addEventListener('change', paint);
      paint();
    }
    ul.addEventListener('click', e => {
      const id = e.target.closest('li')?.dataset.id;
      if (!id || !now) return;
      now.value = id;
      now.dispatchEvent(new Event('change', { bubbles: true }));
      sheet.hidePopover();
    });
  }
  // Um link para uma parte da edição, como os da legalidade, também a abre.
  const aimed = location.hash.startsWith('#parte-') && document.getElementById(location.hash.slice(1));
  if (aimed) { aimed.open = true; aimed.scrollIntoView(); }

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
