(function () {
  'use strict';
  const noPlans = 'No plans yet :( check our GitHub or website for more roadmap plans <3';
  const sections = Object.freeze([
    ['newFeatures', 'Here is what’s new', 'No new features listed for this build.'],
    ['fixes', 'Here is what we fixed', 'No fixes listed for this build.'],
    ['removed', 'Here is what we removed', 'Nothing removed in this build.'],
    ['nextPlans', 'Here is our plan for the next update', noPlans]
  ]);
  const bounded = (value, maximum = 1200) => typeof value === 'string' ? value.trim().slice(0, maximum) : '';

  function render(container, summary) {
    if (!container || typeof container.replaceChildren !== 'function') return;
    const document = container.ownerDocument;
    const create = (tag, className, value) => {
      const element = document.createElement(tag);
      if (className) element.className = className;
      if (value !== undefined) element.textContent = value;
      return element;
    };
    container.classList.add('release-summary');
    container.replaceChildren();
    if (!summary || typeof summary !== 'object') {
      container.append(create('p', 'release-summary-empty', 'The release summary is unavailable.'));
      return;
    }
    const heading = create('header', 'release-summary-header');
    const displayVersion = bounded(summary.displayVersion || summary.version, 32);
    heading.append(create('h3', 'release-summary-title', bounded(summary.header, 120) || 'The ' + displayVersion + ' Update is Here!'));
    const build = create('div', 'release-summary-build');
    build.append(create('h4', 'release-summary-build-label', 'Current build'));
    build.append(create('p', 'release-summary-build-value', bounded(summary.currentBuild, 200) || [bounded(summary.version, 32), bounded(summary.name, 120)].filter(Boolean).join(' - ')));
    heading.append(build); container.append(heading);

    if (bounded(summary.error)) container.append(create('p', 'release-summary-error', bounded(summary.error)));
    const grid = create('div', 'release-summary-grid');
    for (const [key, title, empty] of sections) {
      const section = create('section', 'release-summary-section');
      section.dataset.releaseSection = key;
      section.append(create('h4', '', title));
      const entries = Array.isArray(summary[key]) ? summary[key].filter(value => typeof value === 'string').slice(0, 30).map(value => bounded(value)).filter(Boolean) : [];
      if (key === 'nextPlans' && entries.length === 0) entries.push(noPlans);
      if (entries.length > 0) {
        const list = create('ul', 'release-summary-list');
        for (const entry of entries) list.append(create('li', '', entry));
        section.append(list);
      } else section.append(create('p', 'release-summary-empty', empty));
      grid.append(section);
    }
    container.append(grid);
  }
  window.corionReleaseSummary = Object.freeze({ render });
})();
