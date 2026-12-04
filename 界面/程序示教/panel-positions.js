(() => {
'use strict';
const layout = document.querySelector('#model-workspace .work');
if (!layout || document.body.classList.contains('program-stage')) return;

const restore = document.getElementById('restorePanelPositions');
const storageKey = 'gzc-teaching-panel-positions-v1';
const ids = ['programPanel', 'teachingControls', 'jointPanel', 'livePosePanel'];
let positions = {};
let order = ids.slice();
try {
  const saved = JSON.parse(localStorage.getItem(storageKey));
  if (saved?.positions) positions = saved.positions;
  if (Array.isArray(saved?.order) && ids.every(id => saved.order.includes(id))) {
    order = saved.order.filter(id => ids.includes(id));
  }
} catch {}
const cards = ids.map(id => {
  const panel = document.getElementById(id);
  const grip = panel.querySelector(':scope > .section-title');
  const saved = positions[id];
  const offset = Array.isArray(saved) && saved.length === 2 && saved.every(Number.isFinite) ? saved : [0, 0];
  const resize = panel.nextElementSibling;
  panel.classList.add('teaching-movable');
  grip.classList.add('teaching-panel-grip');
  grip.tabIndex = 0;
  grip.title = '拖动换位，双击标题复位';
  return { id, panel, grip, resize, offset, drawn: [0, 0] };
});

function render() {
  const bounds = layout.getBoundingClientRect();
  for (const card of cards) {
    const { panel, grip, resize, offset, drawn } = card;
    if (panel.hidden || !bounds.width) continue;
    const rect = panel.getBoundingClientRect();
    const left = rect.left - drawn[0];
    const top = rect.top - drawn[1];
    const visibleWidth = Math.min(80, rect.width);
    const visibleHeight = grip.getBoundingClientRect().bottom - rect.top + 8;
    const x = Math.min(bounds.right - visibleWidth - left,
      Math.max(bounds.left + visibleWidth - rect.width - left, offset[0]));
    const y = Math.min(bounds.bottom - visibleHeight - top, Math.max(bounds.top - top, offset[1]));
    const moved = offset.some(Boolean);
    card.drawn = moved ? [x, y] : [0, 0];
    const translate = moved ? card.drawn.map(value => value + 'px').join(' ') : '';
    panel.style.translate = resize.style.translate = translate;
    panel.style.zIndex = resize.style.zIndex = moved ? String(5 + order.indexOf(card.id)) : '';
    panel.toggleAttribute('data-moved', moved);
  }
  restore.hidden = cards.every(card => !card.offset.some(Boolean));
}

function save() {
  const positions = Object.fromEntries(cards.map(card => [card.id, card.offset]));
  try { localStorage.setItem(storageKey, JSON.stringify({ positions, order })); } catch {}
}

function raise(card) {
  order = order.filter(id => id !== card.id).concat(card.id);
  render();
}

const arrows = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
const isControl = target => target.closest('button,input,label,select,a');
for (const card of cards) {
  let drag;
  const { grip, panel } = card;
  function reset() {
    card.offset = [0, 0];
    render();
    save();
  }
  panel.addEventListener('pointerdown', () => {
    if (card.offset.some(Boolean)) raise(card);
  });
  grip.addEventListener('pointerdown', event => {
    if (event.button !== 0 || !event.isPrimary || isControl(event.target)) return;
    drag = { id: event.pointerId, x: event.clientX, y: event.clientY, origin: card.drawn };
    grip.setPointerCapture(event.pointerId);
  });
  grip.addEventListener('pointermove', event => {
    if (drag?.id !== event.pointerId) return;
    const dx = event.clientX - drag.x;
    const dy = event.clientY - drag.y;
    if (!drag.moved && Math.hypot(dx, dy) < 5) return;
    if (!drag.moved) {
      drag.moved = true;
      panel.classList.add('dragging');
      raise(card);
    }
    card.offset = [drag.origin[0] + dx, drag.origin[1] + dy];
    render();
  });
  grip.addEventListener('lostpointercapture', () => {
    if (drag?.moved) {
      card.offset = card.drawn;
      panel.classList.remove('dragging');
      render();
      save();
    }
    drag = null;
  });
  grip.addEventListener('dblclick', event => {
    if (!isControl(event.target)) reset();
  });
  grip.addEventListener('keydown', event => {
    if (event.target !== grip) return;
    if (event.key === 'Home') {
      event.preventDefault();
      reset();
      return;
    }
    const direction = arrows[event.key];
    if (!direction) return;
    event.preventDefault();
    const step = event.shiftKey ? 48 : 16;
    card.offset = card.drawn.map((value, index) => value + direction[index] * step);
    raise(card);
    card.offset = card.drawn;
    render();
    save();
  });
}
restore.addEventListener('click', () => {
  for (const card of cards) card.offset = [0, 0];
  order = ids.slice();
  render();
  save();
});
const observer = new ResizeObserver(render);
observer.observe(layout);
for (const { panel } of cards) observer.observe(panel);
render();
})();
