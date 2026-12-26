import { button, type Place } from './live-panel.ts';
import { make } from './panel.ts';
import { LONGEST_LABEL, MOST_SAVED, type SavedPlaces } from './saved.ts';

export const NOT_KEPT = 'This browser would not keep it.';

/** "Save this place", the name to give it, and what came of it. One element that stays, so that what is typed is not drawn over. */
export function saveBox(saved: SavedPlaces, place: () => Place): HTMLElement {
  const box = make('div', 'save');
  box.dataset.id = 'save';
  const says = (text: string, focus: boolean) => {
    const said = make('p', 'soft', text);
    said.setAttribute('role', 'status');
    said.tabIndex = -1;
    box.replaceChildren(said);
    if (focus) said.focus({ preventScroll: true });
  };
  const start = (focus: boolean) => {
    const known = saved.find(place().group);
    if (known) return says(known.label === known.name ? 'Saved' : `Saved as ${known.label}`, focus);
    const open = button('Save this place', 'plain', ask, 'save-open');
    box.replaceChildren(open);
    if (focus) open.focus({ preventScroll: true });
  };
  const ask = () => {
    if (saved.full) return says(`You have ${MOST_SAVED} saved places. Remove one under “Where to?” first.`, true);
    const name = make('input', 'search'), form = make('form', 'save-form'), keep = button('Save', 'act', () => {}, 'save-keep');
    name.maxLength = LONGEST_LABEL;
    name.placeholder = place().name;
    name.autocomplete = 'off';
    keep.type = 'submit';
    form.append(make('label', '', 'Your name for it, such as Home', name), make('div', 'acts', keep, button('Not now', 'plain', () => start(true), 'save-not')));
    form.onsubmit = event => {
      event.preventDefault();
      if (saved.add(place(), name.value)) start(true); else says(NOT_KEPT, true);
    };
    box.replaceChildren(form);
    name.focus();
  };
  start(false);
  return box;
}
