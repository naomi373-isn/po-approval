// Signature pads: draw, or type a name (drawn in a handwriting font). The result is a PNG in the hidden input.
(() => {
    for (const pad of document.querySelectorAll('[data-sigpad]')) {
        const canvas = pad.querySelector('canvas');
        const input = pad.querySelector('input[type=hidden]');
        const typed = pad.querySelector('.sig-type');
        const ok = pad.querySelector('.sigpad-ok');
        const ctx = canvas.getContext('2d');
        let mode = 'draw', drawing = false, strokes = 0, last = null;

        const pen = () => { ctx.lineWidth = 2.4; ctx.lineCap = 'round'; ctx.lineJoin = 'round'; ctx.strokeStyle = '#1c2145'; ctx.fillStyle = '#1c2145'; };
        const wipe = () => { ctx.clearRect(0, 0, canvas.width, canvas.height); input.value = ''; strokes = 0; ok.hidden = true; pad.classList.remove('has-ink'); };
        const changed = () => pad.dispatchEvent(new CustomEvent('signed', { bubbles: true }));
        pen();

        // ----- Draw -----
        const at = e => {
            const r = canvas.getBoundingClientRect();
            return { x: (e.clientX - r.left) * canvas.width / r.width, y: (e.clientY - r.top) * canvas.height / r.height };
        };
        canvas.addEventListener('pointerdown', e => {
            if (mode !== 'draw') return;
            drawing = true; last = at(e); canvas.setPointerCapture(e.pointerId); pad.classList.add('has-ink');
        });
        canvas.addEventListener('pointermove', e => {
            if (!drawing) return;
            const p = at(e);
            ctx.beginPath(); ctx.moveTo(last.x, last.y); ctx.lineTo(p.x, p.y); ctx.stroke();
            last = p; strokes++;
        });
        const end = () => {
            if (!drawing) return;
            drawing = false;
            if (strokes > 3) { input.value = canvas.toDataURL('image/png'); ok.hidden = false; }
            changed();
        };
        canvas.addEventListener('pointerup', end);
        canvas.addEventListener('pointerleave', end);

        // ----- Type -----
        typed.addEventListener('input', () => {
            wipe();
            const name = typed.value.trim();
            if (name.length < 2) { changed(); return; }
            // match the canvas to its on-screen size so the name is not stretched or cut off
            const w = Math.round(canvas.clientWidth * 2), h = Math.round(canvas.clientHeight * 2);
            if (w > 0 && h > 0 && (canvas.width !== w || canvas.height !== h)) { canvas.width = w; canvas.height = h; }
            ctx.fillStyle = '#1c2145'; ctx.textBaseline = 'middle';
            let size = Math.round(canvas.height * 0.5);
            do { ctx.font = `italic ${size}px "Segoe Script", "Brush Script MT", "Lucida Handwriting", cursive`; size -= 2; }
            while (ctx.measureText(name).width > canvas.width - 40 && size > 14);
            ctx.fillText(name, 20, canvas.height * 0.5);
            pad.classList.add('has-ink');
            input.value = canvas.toDataURL('image/png');
            ok.hidden = false;
            changed();
        });

        // ----- Switch between Draw and Type -----
        for (const tab of pad.querySelectorAll('[data-mode]')) {
            tab.addEventListener('click', () => {
                mode = tab.dataset.mode;
                pad.querySelectorAll('[data-mode]').forEach(t => t.classList.toggle('on', t === tab));
                typed.hidden = mode !== 'type';
                pad.classList.toggle('typing', mode === 'type');
                wipe(); typed.value = ''; pen(); changed();
                if (mode === 'type') typed.focus();
            });
        }

        pad.querySelector('.sigpad-clear').addEventListener('click', () => { wipe(); typed.value = ''; changed(); });
    }
})();
