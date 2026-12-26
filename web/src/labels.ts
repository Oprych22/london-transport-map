/** left, top, right, bottom, in pixels. */
export type Box = [number, number, number, number];
/** first: the chosen vehicle's, which is always there. */
export interface Label { key: string; text: string; x: number; y: number; alpha: number; align: CanvasTextAlign; first: boolean; box: Box }

const NEW_ROOM = 4;

/** The labels that fit beside the names on the map and each other. Those of the last frame go first and a new one needs more room, or two that pass would flicker. */
export function choose(labels: Label[], names: Box[], before: ReadonlySet<string>): Label[] {
  const taken = [...names], rank = (l: Label) => (l.first ? 0 : before.has(l.key) ? 1 : 2);
  return [...labels].sort((a, b) => rank(a) - rank(b)).filter(label => {
    const room = before.has(label.key) ? 0 : NEW_ROOM, [left, top, right, bottom] = label.box;
    if (!label.first && taken.some(t => left - room < t[2] && right + room > t[0] && top - room < t[3] && bottom + room > t[1])) return false;
    taken.push(label.box);
    return true;
  });
}
