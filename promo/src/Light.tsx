import { useLayoutEffect, useRef } from 'react';
import { levels } from './levels';

const tau = Math.PI * 2;
export const power = (f: number) => {
  const i = Math.floor(f);
  return [0.16, 0.23, 0.27, 0.2, 0.14].reduce((n, x, j) => n + x * (levels[i + j - 2] || 0), 0);
};

export const Light = ({
  f,
  y = 665,
  depth = 1,
  ring = 0,
  accent = 0,
}: {
  f: number;
  y?: number;
  depth?: number;
  ring?: number;
  accent?: number;
}) => {
  const el = useRef<HTMLCanvasElement>(null);
  useLayoutEffect(() => {
    const c = el.current!.getContext('2d')!;
    c.setTransform(4 / 3, 0, 0, 4 / 3, 0, 0);
    c.clearRect(0, 0, 1920, 1080);
    const t = f * 0.026,
      beat = power(f);
    const colors = ['#5fffe1', '#77bbff', '#dab4ff'];
    c.globalCompositeOperation = 'lighter';
    // Distant suspended particles have different speeds according to their depth.
    for (let i = 1; i < 244; i++) {
      const size = 1.3 + 0.9 * Math.sin(i * 73);
      c.fillStyle = colors[i % 3];
      c.globalAlpha = (0.115 + 0.1 * Math.cos(i + f * 0.045)) * size;
      c.beginPath();
      c.arc(
        (i * 719 + size * f * 0.46) % 1920,
        540 + 544 * Math.sin(i * 44 + f * 0.00022 * size),
        size,
        0,
        tau,
      );
      c.fill();
    }
    if (ring > 0) {
      c.save();
      c.translate(1360, 536);
      c.scale(ring, ring);
      const grad = c.createLinearGradient(-300, -240, 320, 300);
      grad.addColorStop(0, colors[accent]);
      grad.addColorStop(0.46, '#70acff');
      grad.addColorStop(1, colors[(accent + 2) % 3]);
      c.strokeStyle = grad;
      for (let k = 0; k < 53; k++) {
        const p = k / 52;
        c.beginPath();
        for (let j = 0; j <= 248; j++) {
          const a = (j / 248) * tau;
          const r =
            328 +
            45 * Math.cos(3 * a + t + p * 4.8) +
            36 * Math.sin(4 * a - 2 * t + p * 3.25) +
            (12 + beat * 34) * Math.sin(7 * a + 2.6 * t + p * 6) +
            p * 25;
          c.lineTo(r * Math.cos(a), r * Math.sin(a));
        }
        c.closePath();
        c.lineWidth = k === 0 ? 2.5 : 1.1;
        c.globalAlpha = 0.26 + 0.15 * Math.cos(p * 11 + t);
        c.stroke();
      }
      for (let j = 0; j < 136; j++) {
        c.rotate(tau / 136);
        c.globalAlpha = 0.21 + 0.19 * Math.sin(j * 6 + t);
        c.fillStyle = colors[accent];
        c.fillRect(221, 0, 4 + 10 * Math.abs(Math.sin(j * 0.097 + t * 3)), 1.7);
      }
      c.restore();
    }
    if (depth > 0) {
      const grad = c.createLinearGradient(0, 0, 1920, 0);
      grad.addColorStop(0, '#957bff');
      grad.addColorStop(0.3, '#6c96ff');
      grad.addColorStop(0.56, '#5ff7ed');
      grad.addColorStop(0.8, '#76ceff');
      grad.addColorStop(1, '#a972ff');
      c.strokeStyle = grad;
      for (let k = 0; k <= 60; k++) {
        const p = k / 60;
        c.beginPath();
        for (let i = 0; i <= 180; i++) {
          const x = i / 180;
          const a = x * 8.2 + t * 0.72;
          const amp = 1 + 0.35 * beat;
          const z =
            Math.sin(a + p * 1.76) * 121 +
            Math.sin(1.56 * a - t * 2 + p * 3.1) * 76 +
            Math.cos(x * 22 + t - p * 1.7) * 37;
          const b = Math.sin(x * 16 + t + Math.sin(t) * 0.7);
          const h = y + depth * (amp * z + 65 * (p - 0.5) * b);
          c.lineTo(x * 1920, h);
        }
        c.globalAlpha = k === 60 ? 0.9 : 0.174 + 0.141 * Math.cos(p * 12.566);
        c.lineWidth = k === 60 ? 2.35 : 1.65;
        c.stroke();
      }
    }
  }, [f, y, depth, ring, accent]);
  return (
    <canvas
      ref={el}
      width={2560}
      height={1440}
      style={{ position: 'absolute', width: 1920, height: 1080, top: 0, left: 0 }}
    />
  );
};
