// Positions are option indices, except for memory sliders which use real units.
export function bindSliderKeys(slider, apply, step = 1) {
  slider.addEventListener('keydown', (event) => {
    if (event.altKey || event.ctrlKey || event.metaKey || slider.classList.contains('is-disabled')
        || slider.getAttribute('aria-disabled') === 'true') return;
    const up = event.key === 'ArrowRight' || event.key === 'ArrowUp';
    if (!up && event.key !== 'ArrowLeft' && event.key !== 'ArrowDown') return;
    event.preventDefault();
    const value = Number(slider.getAttribute('aria-valuenow'));
    const min = Number(slider.getAttribute('aria-valuemin'));
    const max = Number(slider.getAttribute('aria-valuemax'));
    const index = up ? Math.floor(value / step) + 1 : Math.ceil(value / step) - 1;
    const next = Math.max(min, Math.min(max, index * step));
    if (up ? next > value : next < value) apply(next);
  });
}
