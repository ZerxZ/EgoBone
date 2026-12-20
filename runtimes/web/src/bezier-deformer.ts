import type { Vec2 } from "./types.js";

/**
 * Clean-room Live2D-compatible Bernstein Cubic Bezier deformers:
 * - 4x4 Cubic Bezier Surface FFD (cheek puff, jaw opening, back-hair S-waves)
 * - 1D Cubic Bezier Path Deformer (eyebrow arch, upper lash curve, open lip curve)
 */
export function cubicBernstein(t: number): [number, number, number, number] {
  const u = Math.max(0, Math.min(1, t));
  const om = 1 - u;
  const om2 = om * om;
  const u2 = u * u;
  return [om2 * om, 3 * om2 * u, 3 * om * u2, u2 * u];
}

export function evaluateBezierSurface4x4(
  deltas16: readonly Vec2[],
  u: number,
  v: number
): Vec2 {
  if (deltas16.length < 16) {
    return { x: 0, y: 0 };
  }
  const bu = cubicBernstein(u);
  const bv = cubicBernstein(v);
  let dx = 0;
  let dy = 0;
  for (let row = 0; row < 4; row++) {
    const wv = bv[row];
    const base = row * 4;
    for (let col = 0; col < 4; col++) {
      const w = wv * bu[col];
      const cp = deltas16[base + col];
      dx += cp.x * w;
      dy += cp.y * w;
    }
  }
  return { x: dx, y: dy };
}

export function evaluateBezierPath1D(
  p0: Vec2,
  p1: Vec2,
  p2: Vec2,
  p3: Vec2,
  t: number
): Vec2 {
  const [b0, b1, b2, b3] = cubicBernstein(t);
  return {
    x: p0.x * b0 + p1.x * b1 + p2.x * b2 + p3.x * b3,
    y: p0.y * b0 + p1.y * b1 + p2.y * b2 + p3.y * b3,
  };
}
