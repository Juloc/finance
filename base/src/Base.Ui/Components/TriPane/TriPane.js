// <b-tripane>: a row with data-pane asks for the part it opens and puts it into the third area (.a3, the one named place), never a page; the step follows (s2), and a way back with data-step only turns the step.
// Without script every one of these is a plain link; so is a row whose part could not be had, at its next press.
import { askPart } from './Swap.js';

const plain = (e) => e.button === 0 && !e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey;

class BTriPane extends HTMLElement {
  #on = (e) => this.#press(e);
  #asked = 0;

  connectedCallback() {
    this.addEventListener('click', this.#on);
    // a wide screen with nothing open yet: the first row of the second area is opened, so the third is not empty (only where the page asks: data-auto)
    if (this.hasAttribute('data-auto') && matchMedia('(min-width: 1251px)').matches) queueMicrotask(() => this.querySelector('.a2 [data-pane] a.tickrow-body')?.click());
  }

  disconnectedCallback() { this.removeEventListener('click', this.#on); }

  #step(n) { this.classList.remove('s0', 's1', 's2'); this.classList.add('s' + n); }

  async #press(e) {
    if (!plain(e)) return;
    const back = e.target.closest('[data-step]');
    if (back) { e.preventDefault(); this.#step(Number(back.dataset.step)); return; }
    const link = e.target.closest('a[data-pane], .tickrow[data-pane] a.tickrow-body');
    if (!link) return;
    const named = link.closest('[data-pane]');
    if (new URL(named.dataset.pane, location.href).origin !== location.origin) return;
    e.preventDefault();
    const was = this.classList.contains('s1') ? 1 : this.classList.contains('s2') ? 2 : 0;
    for (const row of this.querySelectorAll('.a2 .tickrow.current')) row.classList.remove('current');
    link.closest('.tickrow')?.classList.add('current');
    if (e.isTrusted) this.#step(2);
    const turn = ++this.#asked;
    try {
      const part = await askPart(named.dataset.pane);
      if (turn !== this.#asked || !part) return;
      const into = this.querySelector('.a3 > .tri-scroll');
      into.replaceChildren(part);
      into.scrollTop = 0;
      history.replaceState(history.state, '', link.href);
    } catch {
      if (turn !== this.#asked) return;
      link.closest('.tickrow')?.classList.remove('current');
      this.#step(was);
      delete named.dataset.pane;
    }
  }
}

customElements.define('b-tripane', BTriPane);
