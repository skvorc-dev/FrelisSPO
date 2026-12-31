import { installVersionSwitcher } from './version-switcher.mjs';

function computeSiteBase() {
  const relMeta = document.querySelector('meta[name="docfx:rel"]');
  const rel = relMeta ? relMeta.getAttribute('content') || './' : './';
  const url = new URL(rel || './', window.location.href);
  return url.pathname.endsWith('/') ? url.pathname : url.pathname + '/';
}

export default {
  start() {
    const siteBase = computeSiteBase();
    const page = (window.location.pathname.slice(siteBase.length) || 'index.html').replace(/^\/+/, '');

    const configureHeader = () => {
      const header = document.querySelector('header');
      if (!header || header.querySelector('.spo-header-links')) return;

      const nav = header.querySelector('nav');
      const brand = header.querySelector('.navbar-brand');
      const navbar = header.querySelector('#navbar');
      if (!nav || !brand) return;

      // Keep brand link scoped to the active version snapshot
      brand.setAttribute('href', siteBase + 'index.html');
      nav.classList.add('frelis-responsive-nav');
      brand.classList.add('frelis-header-brand');

      const search = header.querySelector('#search') || header.querySelector('input[type="search"]')?.closest('form');
      if (search) search.classList.add('frelis-search-host');

      // Primary navigation links (explicit Home link + core entry points)
      const navLinks = document.createElement('div');
      navLinks.className = 'spo-header-links';

      const makeLink = (label, href, { external = false, active = false } = {}) => {
        const a = document.createElement('a');
        a.className = 'spo-nav-link';
        a.href = href;
        if (active) {
          a.setAttribute('aria-current', 'page');
          a.classList.add('is-active');
        }
        if (external) {
          a.target = '_blank';
          a.rel = 'noopener noreferrer';
          a.textContent = label;
          const arrow = document.createElement('span');
          arrow.setAttribute('aria-hidden', 'true');
          arrow.className = 'spo-nav-arrow';
          arrow.textContent = '↗';
          a.append(' ', arrow);
        } else {
          a.textContent = label;
        }
        return a;
      };

      navLinks.append(
        makeLink('Home', siteBase + 'index.html', { active: page === 'index.html' || page === '' }),
        makeLink('First steps', siteBase + 'first-steps.html', { active: page === 'first-steps.html' }),
        makeLink('Benchmarks', siteBase + 'benchmarks.html', { active: page === 'benchmarks.html' }),
        makeLink('GitHub', 'https://github.com/skvorc-dev/FrelisSPO', { external: true }),
      );

      // Accessible SPO docs dropdown (SPO + SPO MiddleTier only; WebAPI omitted until docs exist)
      const wrap = document.createElement('div');
      wrap.className = 'frelis-family-nav';

      const toggle = document.createElement('button');
      toggle.type = 'button';
      toggle.className = 'frelis-family-button';
      toggle.setAttribute('aria-expanded', 'false');
      toggle.setAttribute('aria-haspopup', 'menu');
      toggle.setAttribute('aria-controls', 'spo-docs-menu');
      toggle.setAttribute('aria-label', 'SPO documentation sections');

      const desktop = document.createElement('span');
      desktop.className = 'frelis-family-long';
      desktop.textContent = 'SPO docs';
      const mobile = document.createElement('span');
      mobile.className = 'frelis-family-short';
      mobile.textContent = 'Docs';
      toggle.append(desktop, mobile, document.createTextNode(' ▾'));

      const panel = document.createElement('div');
      panel.id = 'spo-docs-menu';
      panel.className = 'frelis-family-menu';
      panel.setAttribute('role', 'menu');
      panel.hidden = true;

      const items = [
        {
          label: 'SPO',
          desc: 'ORM core, source generators & ObjectSpace',
          href: siteBase + 'index.html',
          icon: siteBase + 'assets/family/core.svg',
          active: page !== 'middle-tier.html',
        },
        {
          label: 'SPO MiddleTier',
          desc: 'Remote ObjectSpace over HTTP & JSON (experimental)',
          href: siteBase + 'middle-tier.html',
          icon: siteBase + 'assets/family/server.svg',
          active: page === 'middle-tier.html',
        },
      ];

      const menuLinks = items.map((item) => {
        const link = document.createElement('a');
        link.className = 'frelis-family-item';
        link.setAttribute('role', 'menuitem');
        link.tabIndex = -1;
        link.href = item.href;
        if (item.active) {
          link.setAttribute('aria-current', 'page');
          link.classList.add('frelis-current');
        }
        const img = document.createElement('img');
        img.src = item.icon;
        img.alt = '';
        img.width = 24;
        img.height = 24;
        img.addEventListener('error', () => img.remove(), { once: true });
        link.append(img);

        const copy = document.createElement('span');
        copy.className = 'frelis-family-item-copy';
        const title = document.createElement('strong');
        title.textContent = item.label;
        const desc = document.createElement('small');
        desc.textContent = item.desc;
        copy.append(title, desc);
        link.append(copy);
        panel.appendChild(link);
        return link;
      });

      const isOpen = () => !panel.hidden;
      const setOpen = (open, focusIndex = null) => {
        panel.hidden = !open;
        toggle.setAttribute('aria-expanded', String(open));
        if (open && focusIndex !== null && menuLinks[focusIndex]) {
          menuLinks[focusIndex].focus();
        }
      };

      toggle.addEventListener('click', () => {
        setOpen(!isOpen());
      });

      toggle.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          setOpen(true, 0);
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          setOpen(true, menuLinks.length - 1);
        } else if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          if (isOpen()) {
            setOpen(false);
          } else {
            setOpen(true, 0);
          }
        }
      });

      panel.addEventListener('keydown', (e) => {
        const idx = menuLinks.indexOf(document.activeElement);
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          const next = idx < 0 ? 0 : (idx + 1) % menuLinks.length;
          menuLinks[next].focus();
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          const prev = idx < 0 ? menuLinks.length - 1 : (idx - 1 + menuLinks.length) % menuLinks.length;
          menuLinks[prev].focus();
        } else if (e.key === 'Home') {
          e.preventDefault();
          menuLinks[0]?.focus();
        } else if (e.key === 'End') {
          e.preventDefault();
          menuLinks[menuLinks.length - 1]?.focus();
        } else if (e.key === 'Escape') {
          e.preventDefault();
          setOpen(false);
          toggle.focus();
        }
      });

      document.addEventListener('pointerdown', (e) => {
        if (isOpen() && !wrap.contains(e.target)) {
          setOpen(false);
        }
      });

      document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && isOpen()) {
          setOpen(false);
          toggle.focus();
        }
      });

      wrap.append(toggle, panel);

      const controls = document.createElement('div');
      controls.className = 'spo-header-controls';
      controls.append(wrap);

      // Put primary links and SPO docs dropdown inside DocFX's collapsible #navbar
      // so mobile users get every link (including Home) via the ⋯ menu button.
      if (navbar) {
        navbar.insertAdjacentElement('afterbegin', navLinks);
        if (search && search.parentElement === navbar) {
          search.insertAdjacentElement('afterend', controls);
        } else {
          navbar.append(controls);
        }
      } else {
        brand.insertAdjacentElement('afterend', navLinks);
        nav.append(controls);
      }

      // Runtime version switcher (renders automatically only when /versions.json has enabled: true)
      installVersionSwitcher(brand).catch(() => {
        // Silent when /versions.json is missing, disabled, or invalid.
      });
    };

    const enhanceFooter = () => {
      const footer = document.querySelector('footer');
      if (!footer || footer.dataset.spoEnhanced === 'true') return;
      footer.dataset.spoEnhanced = 'true';

      const year = new Date().getFullYear();
      footer.classList.add('spo-footer');
      footer.innerHTML = `
        <div class="spo-footer-inner">
          <div class="spo-footer-brand">
            <a href="${siteBase}index.html" class="spo-footer-logo">
              <img src="${siteBase}assets/logo.svg" alt="" width="24" height="24" />
              <span>Frelis SPO</span>
            </a>
            <p class="spo-footer-note">Open-source .NET ORM ecosystem (in development, no stable release yet).</p>
            <a href="https://www.skvorc.dev" target="_blank" rel="noopener noreferrer" class="spo-footer-publisher">
              <img src="${siteBase}assets/skvorc-dev.svg" alt="Škvorc Development" width="120" height="27" />
            </a>
          </div>
          <div class="spo-footer-cols">
            <div>
              <h3>SPO Docs</h3>
              <ul>
                <li><a href="${siteBase}index.html">Home</a></li>
                <li><a href="${siteBase}first-steps.html">First steps</a></li>
                <li><a href="${siteBase}middle-tier.html">SPO MiddleTier</a></li>
                <li><a href="${siteBase}benchmarks.html">Benchmarks</a></li>
                <li><a href="${siteBase}llms.txt">llms.txt</a></li>
              </ul>
            </div>
            <div>
              <h3>Frelis Ecosystem</h3>
              <ul>
                <li><a href="https://frelis.dev" target="_blank" rel="noopener noreferrer">Frelis DevTools ↗</a></li>
                <li><a href="https://docs.frelis.dev" target="_blank" rel="noopener noreferrer">DevTools Docs ↗</a></li>
                <li><a href="https://frelisone.app" target="_blank" rel="noopener noreferrer">Frelis One ERP ↗</a></li>
                <li><a href="https://frelis.app" target="_blank" rel="noopener noreferrer">Frelis One Cloud ↗</a></li>
                <li><a href="https://www.skvorc.dev" target="_blank" rel="noopener noreferrer">Škvorc Development ↗</a></li>
              </ul>
            </div>
            <div>
              <h3>Project</h3>
              <ul>
                <li><a href="https://github.com/skvorc-dev/FrelisSPO" target="_blank" rel="noopener noreferrer">GitHub ↗</a></li>
                <li><a href="${siteBase}status.html">Development status</a></li>
                <li><a href="${siteBase}provider-guide.html">Provider guide</a></li>
              </ul>
            </div>
          </div>
        </div>
        <div class="spo-footer-bottom">
          <span>© ${year} Škvorc Development · Frelis — a brand by Škvorc Development</span>
        </div>
      `;
    };

    const run = () => {
      configureHeader();
      enhanceFooter();
      if (document.querySelector('article .spo-home')) {
        document.body.classList.add('spo-is-home');
      }
    };

    if (document.readyState === 'loading') {
      document.addEventListener('DOMContentLoaded', run, { once: true });
    } else {
      run();
    }
  },
};
