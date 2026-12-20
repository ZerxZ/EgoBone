import type { EgoHeadPose25Grid, EgoSpringChain, Vec2 } from "./types.js";

export interface PendulumParticle {
  x: number;
  y: number;
  lastX: number;
  lastY: number;
  vx: number;
  vy: number;
  lastGravX: number;
  lastGravY: number;
  radius: number;
  mobility: number;
  delay: number;
  acceleration: number;
}

/**
 * Clean-room Live2D Physics3-inspired fixed-rate multi-segment pendulum chain
 * with sub-frame interpolation, air-resistance angular damping, and head-motion inertia.
 */
export class PendulumChainInstance {
  readonly chain: EgoSpringChain;
  readonly particles: PendulumParticle[];
  private readonly fixedDt = 1 / 60;
  private remainTime = 0;
  private prevAnglesDeg: number[];
  private curAnglesDeg: number[];
  private smoothInputX = 0;
  private smoothInputY = 0;
  private smoothTiltDeg = 0;

  constructor(chain: EgoSpringChain, segmentCount = 3) {
    this.chain = chain;
    const count = Math.max(2, segmentCount + 1);
    const segLen = 40;
    const mobility = Math.max(0.45, Math.min(0.95, 1 - chain.damping * 0.25));
    const delay = Math.max(0.4, Math.min(1.2, 8.0 / Math.max(2.0, chain.stiffness)));

    this.particles = [];
    for (let i = 0; i < count; i++) {
      this.particles.push({
        x: 0,
        y: -i * segLen,
        lastX: 0,
        lastY: -i * segLen,
        vx: 0,
        vy: 0,
        lastGravX: 0,
        lastGravY: -1,
        radius: segLen,
        mobility: mobility * (0.95 - i * 0.04),
        delay: delay * (0.85 + i * 0.15),
        acceleration: Math.max(0.5, chain.gravity * 1.4),
      });
    }
    this.prevAnglesDeg = new Array(count).fill(0);
    this.curAnglesDeg = new Array(count).fill(0);
  }

  /**
   * Steps fixed-60Hz pendulum simulation and returns interpolated segment angles in degrees.
   */
  step(
    dt: number,
    rootInputX: number,
    rootInputY: number,
    gravityTiltDeg: number,
    windX = 0,
    windY = 0
  ): number[] {
    if (dt > 0) {
      this.remainTime = Math.min(0.25, this.remainTime + dt);
      while (this.remainTime >= this.fixedDt) {
        for (let i = 0; i < this.curAnglesDeg.length; i++) {
          this.prevAnglesDeg[i] = this.curAnglesDeg[i];
        }

        const w = this.fixedDt / this.remainTime;
        this.smoothInputX += (rootInputX - this.smoothInputX) * w;
        this.smoothInputY += (rootInputY - this.smoothInputY) * w;
        this.smoothTiltDeg += (gravityTiltDeg - this.smoothTiltDeg) * w;

        this.stepFixed(this.smoothInputX, this.smoothInputY, this.smoothTiltDeg, windX, windY);
        this.remainTime -= this.fixedDt;
      }
    }

    const alpha = Math.max(0, Math.min(1, this.remainTime / this.fixedDt));
    const out = new Array<number>(this.curAnglesDeg.length);
    for (let i = 0; i < out.length; i++) {
      out[i] = this.prevAnglesDeg[i] * (1 - alpha) + this.curAnglesDeg[i] * alpha;
    }
    return out;
  }

  private stepFixed(
    rootX: number,
    rootY: number,
    tiltDeg: number,
    windX: number,
    windY: number
  ): void {
    const airResistance = 5.0;
    const tiltRad = (tiltDeg * Math.PI) / 180;
    const gravX = Math.sin(tiltRad);
    const gravY = -Math.cos(tiltRad);
    const maxAngleRad = (this.chain.maxAngleDegrees * Math.PI) / 180;

    const p0 = this.particles[0];
    p0.lastX = p0.x;
    p0.lastY = p0.y;
    p0.x = rootX;
    p0.y = rootY;
    this.curAnglesDeg[0] = 0;

    for (let i = 1; i < this.particles.length; i++) {
      const p = this.particles[i];
      const prev = this.particles[i - 1];
      p.lastX = p.x;
      p.lastY = p.y;

      const stepDelay = p.delay * this.fixedDt * 30;
      const forceX = gravX * p.acceleration + windX * this.chain.windScale * 0.015;
      const forceY = gravY * p.acceleration + windY * this.chain.windScale * 0.015;

      // Turn segment gently toward updated gravity vector damped by air resistance
      const turn = angleBetween(p.lastGravX, p.lastGravY, gravX, gravY) / airResistance;
      const dx0 = p.x - prev.x;
      const dy0 = p.y - prev.y;
      const ct = Math.cos(turn);
      const st = Math.sin(turn);
      let nx = prev.x + (dx0 * ct - dy0 * st) + p.vx * stepDelay + forceX * stepDelay * stepDelay;
      let ny = prev.y + (dx0 * st + dy0 * ct) + p.vy * stepDelay + forceY * stepDelay * stepDelay;

      let segX = nx - prev.x;
      let segY = ny - prev.y;
      const len = Math.hypot(segX, segY) || 1;
      segX /= len;
      segY /= len;

      // Clamp angle relative to straight-down rest axis (-Y)
      const angleFromDown = Math.atan2(segX, -segY);
      const clampedAngle = Math.max(-maxAngleRad, Math.min(maxAngleRad, angleFromDown));
      p.x = prev.x + Math.sin(clampedAngle) * p.radius;
      p.y = prev.y - Math.cos(clampedAngle) * p.radius;

      if (stepDelay > 1e-5) {
        p.vx = ((p.x - p.lastX) / stepDelay) * p.mobility;
        p.vy = ((p.y - p.lastY) / stepDelay) * p.mobility;
      }
      p.lastGravX = gravX;
      p.lastGravY = gravY;
      this.curAnglesDeg[i] = (clampedAngle * 180) / Math.PI;
    }
  }
}

export function evaluateHeadPoseGrid(
  grid: EgoHeadPose25Grid | null | undefined,
  slotId: string,
  angleXDeg: number,
  angleYDeg: number
): Vec2 {
  if (!grid || grid.samples.length !== 25) {
    return { x: 0, y: 0 };
  }

  const gx = Math.max(0, Math.min(4, (angleXDeg + 30) / 15));
  const gy = Math.max(0, Math.min(4, (angleYDeg + 30) / 15));
  const x0 = Math.floor(gx);
  const x1 = Math.min(4, x0 + 1);
  const y0 = Math.floor(gy);
  const y1 = Math.min(4, y0 + 1);
  const tx = gx - x0;
  const ty = gy - y0;

  const s00 = grid.samples[y0 * 5 + x0]?.slotOffsets[slotId] ?? { x: 0, y: 0 };
  const s10 = grid.samples[y0 * 5 + x1]?.slotOffsets[slotId] ?? { x: 0, y: 0 };
  const s01 = grid.samples[y1 * 5 + x0]?.slotOffsets[slotId] ?? { x: 0, y: 0 };
  const s11 = grid.samples[y1 * 5 + x1]?.slotOffsets[slotId] ?? { x: 0, y: 0 };

  const topX = s00.x + (s10.x - s00.x) * tx;
  const topY = s00.y + (s10.y - s00.y) * tx;
  const botX = s01.x + (s11.x - s01.x) * tx;
  const botY = s01.y + (s11.y - s01.y) * tx;

  return {
    x: topX + (botX - topX) * ty,
    y: topY + (botY - topY) * ty,
  };
}

function angleBetween(ax: number, ay: number, bx: number, by: number): number {
  const cross = ax * by - ay * bx;
  const dot = ax * bx + ay * by;
  return Math.atan2(cross, dot);
}
