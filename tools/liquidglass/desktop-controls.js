import { createApp, h, onMounted, ref, watchEffect } from 'vue';
import GlassButton from 'liquidglass/GlassButton.vue';
import GlassCheckbox from 'liquidglass/GlassCheckbox.vue';
import GlassSelect from 'liquidglass/GlassSelect.vue';
import GlassDateReel from 'liquidglass/GlassDateReel.vue';
import GlassSlideToConfirm from 'liquidglass/GlassSlideToConfirm.vue';

const channel = window.chrome?.webview;
const panel = ref({ controls: [], dark: false, revision: 0 });
let previousHeight = 0;
let slideReply;

function send(message) {
  channel?.postMessage(message);
}

function choose(control, value) {
  if (!control.disabled) send({ kind: 'change', index: control.index, value, revision: panel.value.revision });
}

function reportHeight() {
  const root = document.querySelector('#controls');
  const open = root.querySelector('[aria-expanded="true"][role="combobox"]');
  const count = open ? Math.max(1, ...panel.value.controls.map(control => control.options?.length ?? 0)) : 0;
  const height = Math.ceil(root.getBoundingClientRect().height) + (open ? Math.min(count * 44 + 25, 303) : 0);
  if (height && height !== previousHeight) {
    previousHeight = height;
    send({ kind: 'height', height });
  }
}

channel?.addEventListener('message', ({ data }) => {
  if (data.kind === 'panel') panel.value = data;
  if (data.kind === 'slideResult' && slideReply) {
    const { resolve, reject } = slideReply;
    slideReply = undefined;
    if (data.error) reject(new Error(data.error));
    else resolve();
  }
});

const render = control => {
  const props = { key: control.index, label: control.label, disabled: control.disabled,
    modelValue: control.value, 'onUpdate:modelValue': value => choose(control, value) };
  switch (control.type) {
    case 'button':
      return h(GlassButton, { key: control.index, size: 'md', type: 'button', disabled: control.disabled,
        onClick: () => choose(control, true) }, { default: () => control.label });
    case 'checkbox':
      return h(GlassCheckbox, props);
    case 'select':
      return h(GlassSelect, { ...props, options: control.options, compact: control.compact,
        placeholder: '请选择' });
    case 'date':
      return h('div', { key: control.index, class: 'date-field' }, [
        h('span', { 'aria-hidden': true }, control.label),
        h(GlassDateReel, { ...props, mode: 'date', locale: 'zh-CN', startYear: 1900, endYear: 9999, intro: false })
      ]);
    case 'slide':
      return h(GlassSlideToConfirm, { key: control.index, label: control.label, threshold: 1, resetAfter: 700,
        disabled: control.disabled, pendingLabel: '正在恢复', successLabel: '已确认', errorLabel: '请核对后再试',
        onConfirm: () => new Promise((resolve, reject) => {
          if (control.disabled) { reject(new Error('当前不可确认')); return; }
          slideReply = { resolve, reject };
          choose(control, true);
        }) });
    default:
      return null;
  }
};

createApp({
  setup() {
    watchEffect(() => document.documentElement.classList.toggle('dark', panel.value.dark));
    onMounted(() => {
      const root = document.querySelector('#controls');
      new ResizeObserver(reportHeight).observe(root);
      new MutationObserver(reportHeight).observe(root, {
        subtree: true, attributes: true, attributeFilter: ['aria-expanded']
      });
      send({ kind: 'ready' });
    });
    return () => h('div', { id: 'controls', class: ['control-stack', panel.value.horizontal && 'control-row'] },
      panel.value.controls.map(render));
  }
}).mount('#mount');
