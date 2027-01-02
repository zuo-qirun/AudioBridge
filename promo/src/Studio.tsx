import * as T from 'three';
import { useLayoutEffect, useRef } from 'react';
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js';

// A small virtual product photography studio with softboxes and an overhead strip.
function environment() {
  const w = 512,
    h = 256,
    data = new Float32Array(w * h * 4);
  const lights = [
    [-0.22, 0.3, 0.05, 0.22, 6, 7, 9],
    [0.31, 0.49, 0.024, 0.29, 2, 8, 9],
    [0.11, 0.47, 0.045, 0.22, 8, 7, 11],
    [-0.12, 0.61, 0.14, 0.018, 3, 3, 5],
    [0.03, 0.14, 0.24, 0.045, 11, 11, 12],
    [-0.39, 0.45, 0.053, 0.26, 6, 4, 13],
    [0.21, 0.75, 0.16, 0.07, 0.7, 0.8, 1],
  ];
  for (let y = 0; y < h; y++)
    for (let x = 0; x < w; x++) {
      const i = 4 * (y * w + x);
      data.set([0.045, 0.055, 0.095, 1], i);
      for (const [u, v, dx, dy, r, g, b] of lights) {
        const d = Math.exp(-(((x / w - 0.5 - u) / dx) ** 6 + ((y / h - v) / dy) ** 6));
        data[i] += d * r;
        data[i + 1] += d * g;
        data[i + 2] += d * b;
      }
    }
  const tex = new T.DataTexture(data, w, h, T.RGBAFormat, T.FloatType);
  tex.mapping = T.EquirectangularReflectionMapping;
  tex.needsUpdate = true;
  return tex;
}
function model() {
  const group = new T.Group();
  const mat = (color: string, metalness: number, roughness: number) =>
    new T.MeshStandardMaterial({ color, metalness, roughness });
  const shell = mat('#c2ccd8', 0.78, 0.29),
    silver = mat('#e2eeff', 0.94, 0.16),
    edge = mat('#435066', 0.93, 0.21),
    black = mat('#080915', 0.23, 0.45),
    cloth = mat('#171820', 0.06, 0.82),
    grille = mat('#121625', 0.35, 0.69);
  const lit = new T.MeshBasicMaterial({ color: '#96fff4' });
  const pattern = new Uint8Array(256 * 256);
  for (let i = 0; i < pattern.length; i++)
    pattern[i] = Math.floor(
      128 + 66 * Math.cos(i * 0.79) * Math.cos((i >> 8) * 1.57) + 49 * Math.sin(i * i * 8.254),
    );
  const weave = new T.DataTexture(pattern, 256, 256, T.RedFormat);
  weave.wrapS = weave.wrapT = T.RepeatWrapping;
  weave.magFilter = T.LinearFilter;
  weave.minFilter = T.LinearMipmapLinearFilter;
  weave.repeat.set(12, 4);
  weave.generateMipmaps = true;
  weave.needsUpdate = true;
  cloth.bumpMap = grille.bumpMap = weave;
  cloth.bumpScale = 0.14;
  grille.bumpScale = 0.2;
  const part = (parent: T.Object3D, g: T.BufferGeometry, m: T.Material, x = 0, y = 0, z = 0) => {
    const node = new T.Mesh(g, m);
    node.position.set(x, y, z);
    parent.add(node);
    return node;
  };
  const arch = (r: number, thick: number, width: number, end: number, m: T.Material) => {
    const pts: number[] = [],
      uv: number[] = [],
      index: number[] = [];
    const curve = (a: number) => Math.sign(a) * Math.pow(Math.abs(a), 0.48);
    for (let i = 0; i <= 112; i++) {
      const angle = (i / 56 - 1) * end;
      for (let j = 0; j <= 48; j++) {
        const t = (j * Math.PI) / 24;
        const depth = r + thick * curve(Math.cos(t));
        pts.push(depth * Math.sin(angle), 0.21 + depth * Math.cos(angle), width * curve(Math.sin(t)));
        uv.push(i / 112, j / 48);
        const v = i * 49 + j;
        if (i < 112 && j < 48) index.push(v, v + 1, v + 49, v + 1, v + 50, v + 49);
      }
    }
    for (let j = 0; j < 46; j++) {
      index.push(0, j + 1, j + 2);
      const a = 112 * 49;
      index.push(a, a + j + 2, a + j + 1);
    }
    const geo = new T.BufferGeometry();
    geo.setAttribute('position', new T.Float32BufferAttribute(pts, 3));
    geo.setAttribute('uv', new T.Float32BufferAttribute(uv, 2));
    geo.setIndex(index);
    geo.computeVertexNormals();
    part(group, geo, m);
  };
  arch(1.997, 0.072, 0.303, 1.97, silver);
  arch(2.02, 0.115, 0.39, 1.39, shell);
  arch(1.85, 0.147, 0.368, 1.245, cloth);
  arch(1.943, 0.036, 0.399, 1.385, edge);
  for (const side of [-1, 1]) {
    const cup = new T.Group();
    group.add(cup);
    cup.position.set(side * 1.69, -1.15, 0);
    cup.rotation.z = side * (0.21 - Math.PI / 2);
    // Local Y runs from the driver through the aluminium back plate.
    const spin = (points: number[][], m: T.Material) => {
      const mesh = part(
        cup,
        new T.LatheGeometry(
          points.map(([r, y]) => new T.Vector2(r, y)),
          144,
        ),
        m,
      );
      mesh.scale.z = 0.8;
      return mesh;
    };
    const fillet = (r: number, y: number, dx: number, dy: number, a: number, b: number) =>
      Array.from({ length: 20 }, (_, i) => {
        const t = (a + (i * (b - a)) / 19) * Math.PI;
        return [r + dx * Math.cos(t), y + dy * Math.sin(t)];
      });
    spin(
      [
        [0, -0.3],
        [0.97, -0.3],
        [1.05, -0.2],
        [1.05, 0],
        [0, 0],
      ],
      black,
    );
    spin([[0, -0.29], ...fillet(0.89, -0.12, 0.196, 0.17, -0.5, 0), [1.086, -0.02], [0, -0.02]], edge);
    spin(
      [
        [0, -0.02],
        [1.083, -0.02],
        [1.084, 0.013],
        [0, 0.013],
      ],
      silver,
    );
    spin(
      [
        [0, 0.011],
        [1.078, 0.011],
        [1.078, 0.072],
        [0, 0.072],
      ],
      black,
    );
    spin([[0, 0.055], [1.08, 0.055], ...fillet(0.77, 0.11, 0.31, 0.332, 0, 0.5), [0, 0.442]], shell);
    spin(
      [
        [0, 0.44],
        [0.765, 0.44],
        [0.761, 0.455],
        [0, 0.455],
      ],
      edge,
    );
    spin(
      [
        [0, 0.452],
        ...fillet(0.704, 0.451, 0.047, 0.038, 0, 0.5),
        ...Array.from({ length: 24 }, (_, i) => [
          (0.704 * (23 - i)) / 24,
          0.489 + 0.039 * (1 - ((23 - i) / 24) ** 2),
        ]),
      ],
      shell,
    );
    spin(
      [
        [0, -0.327],
        [0.79, -0.327],
        [0.78, -0.31],
        [0, -0.31],
      ],
      grille,
    );
    spin([...fillet(0.82, -0.546, 0.268, 0.293, -1, 1)], cloth);
    spin(fillet(1.084, -0.54, 0.009, 0.018, -1, 1), black);
    spin(fillet(1.076, 0.079, 0.007, 0.009, -1, 1), silver);
    for (let j = -2; j <= 2; j++) {
      const glyph = part(
        cup,
        new RoundedBoxGeometry([0.18, 0.37, 0.56, 0.29, 0.13][j + 2], 0.036, 0.052, 4, 0.012),
        edge,
        0,
        0.522,
        j * 0.096,
      );
      glyph.rotation.y = 0.001;
    }
    for (let j = 0; j < 6; j++) {
      part(
        cup,
        new T.SphereGeometry(0.018, 16, 12),
        black,
        0.087 * (j - 2.5),
        0.13,
        0.859 - 0.003 * (j - 2.5) ** 2,
      );
    }
    part(
      cup,
      new RoundedBoxGeometry(0.32, 0.085, 0.065, 5, 0.031),
      silver,
      0.49,
      0.122,
      0.76,
    ).rotation.y = 0.371;
    part(cup, new RoundedBoxGeometry(0.123, 0.032, 0.031, 4, 0.015), lit, 0.135, 0.203, 0.83);
    const yoke = part(
      group,
      new RoundedBoxGeometry(0.235, 0.43, 0.69, 6, 0.1),
      edge,
      side * 1.997,
      0.445,
      0,
    );
    yoke.rotation.z = side * 0.116;
    part(
      group,
      new RoundedBoxGeometry(0.226, 0.063, 0.68, 4, 0.03),
      silver,
      side * 2.011,
      0.352,
      0,
    ).rotation.z = side * 0.116;
  }
  return { group, weave };
}

function stage(canvas: HTMLCanvasElement) {
  const renderer = new T.WebGLRenderer({
    canvas,
    alpha: true,
    antialias: true,
    preserveDrawingBuffer: true,
  });
  renderer.setSize(1760, 1760, false);
  renderer.toneMapping = T.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.05;
  const scene = new T.Scene(),
    cam = new T.PerspectiveCamera(27, 1, 0.1, 100);
  const env = environment();
  scene.environment = env;
  const { group, weave } = model();
  scene.add(group);
  const light = (x: number, y: number, z: number, col: string, intensity: number) => {
    const lamp = new T.DirectionalLight(col, intensity);
    lamp.position.set(x, y, z);
    scene.add(lamp);
    return lamp;
  };
  light(-3, 5, 3, '#f4f8ff', 2.3);
  light(3, 2, -5, '#49ffed', 5.5);
  light(-3, -2, -3, '#9261ff', 4.3);
  const key = light(2.2, 3, 1, '#ecedff', 1.1);
  return {
    draw: (t: number, cover: boolean) => {
      const intro = cover ? 0 : Math.pow(Math.max(0, 1 - t / 55), 3);
      group.rotation.set(
        0.18 + 0.18 * intro + 0.08 * Math.sin(t * 0.032),
        -0.83 - 0.67 * intro + 0.0022 * t,
        0.26 - 0.44 * intro + 0.08 * Math.cos(t * 0.025),
        'ZXY',
      );
      group.position.set(-0.19 * intro, 1.59 * intro, 0);
      key.position.x = 5 * Math.sin(t * 0.046);
      cam.position.z = 12.9 - 7.08 * intro - 0.003 * t;
      renderer.render(scene, cam);
    },
    dispose: () => {
      group.traverse((o) => {
        if (o instanceof T.Mesh) {
          o.geometry.dispose();
          o.material.dispose();
        }
      });
      weave.dispose();
      env.dispose();
      renderer.dispose();
      renderer.forceContextLoss();
    },
  };
}

export const Headphones = ({ time, cover = false }: { time: number; cover?: boolean }) => {
  const canvas = useRef<HTMLCanvasElement>(null),
    studio = useRef<ReturnType<typeof stage> | null>(null);
  useLayoutEffect(() => {
    studio.current = stage(canvas.current!);
    return () => studio.current?.dispose();
  }, []);
  useLayoutEffect(() => studio.current?.draw(time, cover), [time, cover]);
  return <canvas ref={canvas} style={{ width: '100%', height: '100%', display: 'block' }} />;
};
