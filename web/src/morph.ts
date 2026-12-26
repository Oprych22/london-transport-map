/** Makes `box` hold what `wanted` holds, changing as little as possible, so that focus, scrolling and a screen reader keep their place. */
export function morph(box: Element, wanted: Node[]): void {
  const focused = document.activeElement, inside = focused !== null && box.contains(focused);
  fit(box, wanted);
  if (!inside || document.activeElement === focused) return;
  // It was moved, or it is gone; then the panel has the focus, so that the keyboard goes on from there.
  const next = focused.isConnected ? focused : box.closest('[tabindex]');
  if (next instanceof HTMLElement) next.focus({ preventScroll: true });
}

const idOf = (node: Node | undefined) => (node instanceof HTMLElement ? node.dataset.id : undefined);

/** What has a data-id is matched by it, the rest by its place. */
function fit(box: Element, wanted: Node[]): void {
  const old = [...box.childNodes], named = new Map(old.map(n => [idOf(n), n] as const).filter(([id]) => id !== undefined)), plain = old.filter(n => idOf(n) === undefined);
  const kept = wanted.map(want => {
    const id = idOf(want), have = id === undefined ? plain.shift() : named.get(id);
    if (have instanceof Text && want instanceof Text) {
      if (have.data !== want.data) have.data = want.data;
      return have;
    }
    if (!(have instanceof HTMLElement && want instanceof HTMLElement && have.tagName === want.tagName)) return want;
    for (const { name } of [...have.attributes]) if (!want.hasAttribute(name)) have.removeAttribute(name);
    for (const { name, value } of want.attributes) if (have.getAttribute(name) !== value) have.setAttribute(name, value);
    have.onclick = want.onclick;
    fit(have, [...want.childNodes]);
    return have;
  });
  const stay = new Set<Node>(kept);
  for (const node of old) if (!stay.has(node)) node.remove();
  kept.forEach((node, i) => { if (box.childNodes[i] !== node) box.insertBefore(node, box.childNodes[i] ?? null); });
}
