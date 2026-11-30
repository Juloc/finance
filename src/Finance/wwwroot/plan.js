/* What the pages of Planung share (PAGES.md "Planung"): the capsule that makes Verträge and Budgets one place, how a cycle is said in words, and the round mark of a contract. */
import { t } from '/base/i18n.js';
import { capsule } from '/base/base.js';
import { avatar } from '/base/parts.js';
import { merchantMark, categoryMark } from '/assign.js';

/** The head of every page of Planung. */
export const planCapsule = (current) => capsule({ label: t('plan.title'), items: [
  { label: t('plan.contracts'), href: '#/contracts', current: current === 'contracts' },
  { label: t('plan.budgets'), href: '#/budgets', current: current === 'budgets' },
  { label: t('plan.forecast'), href: '#/forecast', current: current === 'forecast' },
] });

/**
 * Whether the tax assistant is on and the years it has rules for (GET /api/tax/settings, read when the app starts and after the switch is changed). STOPGAP (PAGES.md "What these pages need from the base"): until the base's capsule()
 * can hide an entry by itself, Analyse's capsule is built with or without "Steuern" from here.
 */
export const taxState = { enabled: false, years: [] };

/** The head of the pages of Analyse (PAGES.md): Auswertung, Sammlungen and, while the assistant is on, Steuern. */
export const analysisCapsule = (current) => capsule({ label: t('analysis.title'), items: [
  { label: t('analysis.tab'), href: '#/analysis', current: current === 'analysis' },
  { label: t('collections.title'), href: '#/collections', current: current === 'collections' },
  ...(taxState.enabled ? [{ label: t('tax.title'), href: '#/tax', current: current === 'tax' }] : []),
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
