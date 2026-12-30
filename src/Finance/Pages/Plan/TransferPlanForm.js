// The sum of the contracts is the one of the account and the day the window was drawn with: after a change of them it says that the preview works it out again.
document.addEventListener('change', (e) => {
  if (!/^(fromId|kind|salary|day|weekday|onceOn)$/.test(e.target.name)) return;
  for (const part of e.target.form?.querySelectorAll('[data-kc]') ?? []) part.hidden = part.dataset.kc === 'new';
});
