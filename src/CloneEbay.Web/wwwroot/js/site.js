// Countdown for auctions: <span data-countdown="ISO date">
function updateCountdowns() {
    document.querySelectorAll('[data-countdown]').forEach(el => {
        const end = new Date(el.dataset.countdown);
        let s = Math.floor((end - new Date()) / 1000);
        if (isNaN(s)) return;
        if (s <= 0) { el.textContent = 'ended'; return; }
        const d = Math.floor(s / 86400); s %= 86400;
        const h = Math.floor(s / 3600); s %= 3600;
        const m = Math.floor(s / 60); s %= 60;
        el.textContent = (d ? d + 'd ' : '') + h + 'h ' + m + 'm ' + s + 's left';
    });
}
updateCountdowns();
setInterval(updateCountdowns, 1000);

function showToast(title, body, link) {
    const box = document.getElementById('toasts');
    if (!box) return;
    const t = document.createElement('div');
    t.className = 'toast';
    t.setAttribute('role', 'status');
    const head = document.createElement('div');
    head.className = 'toast-header';
    const strong = document.createElement('strong');
    strong.className = 'me-auto';
    strong.textContent = title;
    const close = document.createElement('button');
    close.className = 'btn-close'; close.setAttribute('data-bs-dismiss', 'toast');
    head.append(strong, close);
    const b = document.createElement('div');
    b.className = 'toast-body';
    b.textContent = body || '';
    if (link) { b.style.cursor = 'pointer'; b.onclick = () => location.href = link; }
    t.append(head, b);
    box.appendChild(t);
    new bootstrap.Toast(t, { delay: 6000 }).show();
}

function bumpBadge(id) {
    const el = document.getElementById(id);
    if (!el) return;
    el.textContent = (parseInt(el.textContent || '0') + 1).toString();
    el.classList.remove('d-none');
}

// Real-time notifications (SignalR)
if (window.signalR) {
    const conn = new signalR.HubConnectionBuilder().withUrl('/hubs/notifications').withAutomaticReconnect().build();
    conn.on('notification', n => { bumpBadge('notif-count'); showToast(n.title, n.content, n.link); });
    conn.start().catch(err => console.warn('Notification hub:', err));
}

// Image gallery
document.querySelectorAll('.gallery-thumb').forEach(img => img.addEventListener('click', () => {
    document.getElementById('gallery-main').src = img.src;
    document.querySelectorAll('.gallery-thumb').forEach(x => x.classList.remove('active'));
    img.classList.add('active');
}));
