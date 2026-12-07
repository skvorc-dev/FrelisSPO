export default {
  start() {
    const configure = () => {
      const header = document.querySelector('header');
      if (!header || header.querySelector('.frelis-family-nav')) return;
      const theme = header.querySelector('[data-bs-theme-value], #theme-toggle, .theme-toggle, [aria-label*="theme" i], [title*="theme" i]');
      const themeHost = theme && (theme.closest('.nav-item') || theme.closest('.dropdown') || theme.parentElement);
      const search = header.querySelector('input[type="search"], input[placeholder*="Search" i]');
      const searchHost = search && (search.closest('form') || search.closest('.search') || search.parentElement);
      const toolbar = document.createElement('div');
      toolbar.className = 'frelis-family-nav';
      const toggle = document.createElement('button');
      toggle.type = 'button';
      toggle.className = 'frelis-family-button';
      toggle.setAttribute('aria-expanded', 'false');
      toggle.setAttribute('aria-haspopup', 'true');
      toggle.setAttribute('aria-label', 'SPO documentation');
      const desktop = document.createElement('span');
      desktop.className = 'frelis-family-long';
      desktop.textContent = 'SPO docs';
      const mobile = document.createElement('span');
      mobile.className = 'frelis-family-short';
      mobile.textContent = 'Docs';
      toggle.append(desktop, mobile, document.createTextNode(' ▾'));
      const panel = document.createElement('div');
      panel.className = 'frelis-family-menu';
      panel.hidden = true;
      // One site for the whole SPO family: the menu switches between the documentation sections, not between sites.
      const products = [
        ['SPO', 'index.html', 'core.svg'],
        ['SPO MiddleTier', 'middle-tier.html', 'server.svg']
      ];
      const page = location.pathname.split('/').pop() || 'index.html';
      products.forEach(([label, file, icon]) => {
        const link = document.createElement('a');
        link.className = 'frelis-family-item';
        link.href = '/' + file;
        if (page === file) {
          link.setAttribute('aria-current', 'page');
          link.classList.add('frelis-current');
        }
        const img = document.createElement('img');
        img.src = '/assets/family/' + icon;
        img.alt = '';
        img.width = 24;
        img.height = 24;
        img.addEventListener('error', () => img.remove(), { once: true });
        link.append(img, document.createTextNode(label));
        panel.appendChild(link);
      });
      const setOpen = open => { panel.hidden = !open; toggle.setAttribute('aria-expanded', String(open)); };
      toggle.addEventListener('click', () => setOpen(panel.hidden));
      document.addEventListener('pointerdown', e => { if (!toolbar.contains(e.target)) setOpen(false); });
      document.addEventListener('keydown', e => { if (e.key === 'Escape') { setOpen(false); toggle.focus(); } });
      toolbar.append(toggle, panel);
      if (themeHost && themeHost.parentElement) {
        themeHost.insertAdjacentElement('beforebegin', toolbar);
        themeHost.classList.add('frelis-theme-host');
      } else if (searchHost && searchHost.parentElement) {
        searchHost.insertAdjacentElement('beforebegin', toolbar);
      } else header.querySelector('nav')?.append(toolbar);
      const nav = toolbar.closest('nav');
      if (nav) nav.classList.add('frelis-responsive-nav');
      const brand = header.querySelector('.navbar-brand');
      if (brand) brand.classList.add('frelis-header-brand');
      if (searchHost) searchHost.classList.add('frelis-search-host');
    };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', configure, { once: true });
    else configure();
  }
};
