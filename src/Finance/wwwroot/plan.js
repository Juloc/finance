/* What the pages of Planung share (PAGES.md "Planung"): the capsule that makes Verträge and Budgets one place, how a cycle is said in words, and the round mark of a contract. */
import { t } from '/base/i18n.js';
import { capsule } from '/base/base.js';
import { avatar } from '/base/parts.js';
import { merchantMark, categoryMark } from '/assign.js';

/** The head of every page of Planung. The forecast joins it with milestone 6. */
export const planCapsule = (current) => capsule({ label: t('plan.title'), items: [
  { label: t('plan.contracts'), href: '#/contracts', current: current === 'contracts' },
  { label: t('plan.budgets'), href: '#/budgets', current: current === 'budgets' },
] });

export const CYCLES = ['weekly', 'monthly', 'quarterly', 'yearly'];

/** "monatlich", "alle 2 Wochen", "alle 6 Monate": the rhythm of a contract in words. */
export const cycleText = (cycle, interval) => (interval > 1 ? t('cycle.every.' + cycle, { n: interval }) : t('cycle.' + cycle));

/** The round mark of a contract: its merchant's picture, else its category's symbol, else the initial. */
export function contractMark(c, data, size) {
  const m = c.merchantId ? data.merchants.get(c.merchantId) : null;
  if (m) return merchantMark(m, data.cats, c.categoryId, size);
  if (c.categoryId) return categoryMark(data.cats, c.categoryId, size);
  return avatar({ name: c.name, size });
}
