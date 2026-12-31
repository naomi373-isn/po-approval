// Signature fields and the signature popup.
//  - A field shows the signature (or "Click to sign"). Clicking it opens the popup.
//  - The popup: Draw, Type (drawn in a handwriting font) or Saved; OK puts it in the field, Cancel changes nothing.
//  - "Use as my default signature" saves it to the account, so next time every field is filled in already.
(() => {
    const modalEl = document.getElementById('sig-modal');
    const fields = [...document.querySelectorAll('[data-sigfield]')];
    if (!modalEl || fields.length === 0) return;

    const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
    const canvas = modalEl.querySelector('canvas');
    const ctx = canvas.getContext('2d');
    const typed = modalEl.querySelector('.sig-type');
    const box = modalEl.querySelector('.sig-box');
    const err = document.getElementById('sig-err');
    const keep = document.getElementById('sig-default');
    const tabs = [...modalEl.querySelectorAll('[data-mode]')];
    const savedTab = modalEl.querySelector('[data-mode=saved]');
    const forget = document.getElementById('sig-forget');
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    let saved = modalEl.dataset.saved || '';
    let target = null, mode = 'draw', drawing = false, strokes = 0, last = null, ink = false;

    // ----- Fields -----
    function setField(field, png, auto) {
        field.querySelector('input[type=hidden]').value = png || '';
        const img = field.querySelector('.sigfield-img');
        img.hidden = !png;
        if (png) img.src = png; else img.removeAttribute('src');
        field.querySelector('.sigfield-empty').hidden = !!png;
        field.querySelector('.sigfield-change').hidden = !png;
        field.classList.toggle('signed', !!png);
        field.classList.toggle('auto', !!auto);
        field.dispatchEvent(new CustomEvent('signed', { bubbles: true }));
    }
    for (const field of fields) {
        if (saved) setField(field, saved, true);                     // the saved signature, filled in
        const open = () => { target = field; modal.show(); };
        field.querySelector('.sigfield-box').addEventListener('click', open);
        field.querySelector('.sigfield-change').addEventListener('click', open);
    }

    // ----- Popup canvas -----
    const pen = () => { ctx.lineWidth = 2.6; ctx.lineCap = 'round'; ctx.lineJoin = 'round'; ctx.strokeStyle = '#1c2145'; ctx.fillStyle = '#1c2145'; };
    function fit() {   // match the canvas to its size on screen (sharp, not stretched)
        const w = Math.round(canvas.clientWidth * 2), h = Math.round(canvas.clientHeight * 2);
        if (w > 0 && h > 0) { canvas.width = w; canvas.height = h; }
        pen();
    }
    function wipe() { ctx.clearRect(0, 0, canvas.width, canvas.height); strokes = 0; ink = false; box.classList.remove('has-ink'); err.textContent = ''; }
    function drawImage(png) {
        const img = new Image();
        img.onload = () => {
            wipe();
            const s = Math.min(canvas.width / img.width, canvas.height / img.height);
            ctx.drawImage(img, (canvas.width - img.width * s) / 2, (canvas.height - img.height * s) / 2, img.width * s, img.height * s);
            ink = true; box.classList.add('has-ink');
        };
        img.src = png;
    }
    function setMode(m) {
        mode = m;
        tabs.forEach(t => t.classList.toggle('on', t.dataset.mode === m));
        typed.hidden = m !== 'type';
        box.classList.toggle('typing', m !== 'draw');
        wipe(); typed.value = '';
        if (m === 'type') typed.focus();
        if (m === 'saved' && saved) drawImage(saved);
    }
    tabs.forEach(t => t.addEventListener('click', () => setMode(t.dataset.mode)));

    const at = e => { const r = canvas.getBoundingClientRect(); return { x: (e.clientX - r.left) * canvas.width / r.width, y: (e.clientY - r.top) * canvas.height / r.height }; };
    canvas.addEventListener('pointerdown', e => {
        if (mode !== 'draw') return;
        drawing = true; last = at(e); canvas.setPointerCapture(e.pointerId); box.classList.add('has-ink'); err.textContent = '';
    });
    canvas.addEventListener('pointermove', e => {
        if (!drawing) return;
        const p = at(e);
        ctx.beginPath(); ctx.moveTo(last.x, last.y); ctx.lineTo(p.x, p.y); ctx.stroke();
        last = p; strokes++;
    });
    const end = () => { if (drawing) { drawing = false; ink = strokes > 3; } };
    canvas.addEventListener('pointerup', end);
    canvas.addEventListener('pointercancel', end);

    typed.addEventListener('input', () => {
        wipe();
        const name = typed.value.trim();
        if (name.length < 2) return;
        ctx.fillStyle = '#1c2145'; ctx.textBaseline = 'middle';
        let size = Math.round(canvas.height * 0.45);
        do { ctx.font = `italic ${size}px "Segoe Script", "Brush Script MT", "Lucida Handwriting", cursive`; size -= 2; }
        while (ctx.measureText(name).width > canvas.width - 48 && size > 14);
        ctx.fillText(name, 24, canvas.height * 0.5);
        ink = true; box.classList.add('has-ink');
    });

    document.getElementById('sig-clear').addEventListener('click', () => { wipe(); typed.value = ''; });

    // Opening: start fresh on Draw (or on Saved if there is one), with the box sized to the popup.
    modalEl.addEventListener('shown.bs.modal', () => {
        fit(); keep.checked = false;
        setMode(saved ? 'saved' : 'draw');
    });

    // ----- Save / forget the default -----
    async function post(handler, data) {
        const body = new URLSearchParams(data);
        const res = await fetch(`/Account/Signature?handler=${handler}`, {
            method: 'POST', body, credentials: 'same-origin',
            headers: { 'RequestVerificationToken': token(), 'Content-Type': 'application/x-www-form-urlencoded' }
        });
        if (!res.ok) throw new Error('Could not save');
    }
    forget.addEventListener('click', async () => {
        try {
            await post('Forget', {});
            saved = ''; savedTab.hidden = true; forget.hidden = true;
            if (mode === 'saved') setMode('draw');
            err.textContent = 'Your saved signature was removed.';
        } catch { err.textContent = 'Could not remove it. Try again.'; }
    });

    document.getElementById('sig-ok').addEventListener('click', async () => {
        if (!ink) { err.textContent = mode === 'type' ? 'Type your name first.' : 'Draw your signature first.'; return; }
        const png = mode === 'saved' ? saved : canvas.toDataURL('image/png');
        if (keep.checked && mode !== 'saved') {
            try { await post('Save', { signature: png }); saved = png; savedTab.hidden = false; forget.hidden = false; }
            catch { err.textContent = 'Signed, but it could not be saved as your default.'; }
        }
        if (target) setField(target, png, false);
        modal.hide();
    });
})();
