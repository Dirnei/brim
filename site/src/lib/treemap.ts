// Squarified treemap layout (Bruls, Huizing, van Wijk), the same idea the app draws with.

export interface Node {
  name: string;
  size: number;
  children?: Node[];
}

export interface Rect {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface Placed<T> extends Rect {
  item: T;
}

function worst(row: number[], side: number): number {
  const sum = row.reduce((a, b) => a + b, 0);
  const max = Math.max(...row);
  const min = Math.min(...row);
  return Math.max((side * side * max) / (sum * sum), (sum * sum) / (side * side * min));
}

export function squarify<T>(items: T[], sizeOf: (item: T) => number, area: Rect): Placed<T>[] {
  const total = items.reduce((sum, item) => sum + sizeOf(item), 0);
  const scale = (area.w * area.h) / total;
  const queue = [...items]
    .sort((a, b) => sizeOf(b) - sizeOf(a))
    .map((item) => ({ item, area: sizeOf(item) * scale }));

  const placed: Placed<T>[] = [];
  let free = { ...area };
  let row: typeof queue = [];

  const layRow = () => {
    const sum = row.reduce((a, r) => a + r.area, 0);
    if (free.w >= free.h) {
      // Column along the left edge.
      const width = sum / free.h;
      let y = free.y;
      for (const r of row) {
        const height = r.area / width;
        placed.push({ item: r.item, x: free.x, y, w: width, h: height });
        y += height;
      }
      free = { x: free.x + width, y: free.y, w: free.w - width, h: free.h };
    } else {
      // Row along the top edge.
      const height = sum / free.w;
      let x = free.x;
      for (const r of row) {
        const width = r.area / height;
        placed.push({ item: r.item, x, y: free.y, w: width, h: height });
        x += width;
      }
      free = { x: free.x, y: free.y + height, w: free.w, h: free.h - height };
    }
    row = [];
  };

  for (const next of queue) {
    const side = Math.min(free.w, free.h);
    const areas = row.map((r) => r.area);
    if (row.length === 0 || worst([...areas, next.area], side) <= worst(areas, side)) {
      row.push(next);
    } else {
      layRow();
      row.push(next);
    }
  }
  if (row.length) layRow();
  return placed;
}

export function inset(rect: Rect, by: number): Rect {
  return { x: rect.x + by, y: rect.y + by, w: Math.max(0, rect.w - 2 * by), h: Math.max(0, rect.h - 2 * by) };
}
