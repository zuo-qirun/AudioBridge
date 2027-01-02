import type { CSSProperties, ReactNode } from 'react';
import {
  AbsoluteFill,
  Audio,
  Composition,
  Img,
  registerRoot,
  Sequence,
  staticFile,
  useCurrentFrame,
} from 'remotion';
import { Screen } from './Film';
import { Headphones } from './Studio';
import { Light, power } from './Light';

const cyan = '#74ffea',
  white = '#f5f8ff',
  dim = '#bdc8e6';
const at = (left: number, top: number): CSSProperties => ({ position: 'absolute', left, top });
const clamp = (t: number) => Math.min(1, Math.max(0, t));
const out = (t: number) => 1 - (1 - clamp(t)) ** 4;
const smooth = (t: number) => clamp(t) ** 2 * (3 - 2 * clamp(t));
const scale = (s: number) => ' scale(' + s + ')';
const move = (x: number, y: number) => ' translate(' + x + 'px,' + y + 'px)';
const reveal = (t: number) => ({ transform: move(0, (1 - out(t / 22)) * 66), opacity: out(t / 19) });
const shine: CSSProperties = {
  background: 'linear-gradient(103deg,#86ffdf 0%,#72e8ff 43%,#afafff 88%)',
  backgroundClip: 'text',
  color: 'transparent',
};
const stage: CSSProperties = {
  fontFamily: 'Microsoft YaHei, sans-serif',
  color: white,
  background: '#060816',
  overflow: 'hidden',
};
const tag: CSSProperties = {
  fontSize: 30,
  fontWeight: 600,
  letterSpacing: 4,
  fontFamily: 'Segoe UI, sans-serif',
  color: cyan,
};
const mark = (f: number, size: number, live = false) => (
  <div
    style={{
      width: size,
      height: size,
      display: 'flex',
      alignItems: 'center',
      justifyContent: 'center',
      gap: size * 0.063,
      borderRadius: size * 0.32,
      background: 'linear-gradient(140deg,#99ffe1 0%,#67f3ff 53%,#929aff)',
      boxShadow: '0 8px 55px #5edfff30, inset 1px 2px 2px #ffffffa8',
    }}
  >
    {[0.23, 0.44, 0.69, 0.38, 0.2].map((h, i) => (
      <div
        key={i}
        style={{
          width: size * 0.073,
          height: size * h * (live ? 1 + power(f) * 0.41 * Math.sin(f * 0.29 + i) : 1),
          background: '#0c1531',
          borderRadius: 99,
        }}
      />
    ))}
  </div>
);
const brand = (f: number) => (
  <div
    style={{
      ...at(123, 86),
      fontFamily: 'Segoe UI',
      display: 'flex',
      alignItems: 'center',
      gap: 16,
      letterSpacing: -1.7,
      fontWeight: 600,
      fontSize: 40,
    }}
  >
    {mark(f, 53)}AudioBridge
  </div>
);

const Background = ({
  f,
  x = 1370,
  y = 525,
  purple = false,
  children,
}: {
  f: number;
  x?: number;
  y?: number;
  purple?: boolean;
  children: ReactNode;
}) => (
  <AbsoluteFill
    style={{
      background:
        'radial-gradient(ellipse 670px 620px at ' +
        (x + 60 * Math.cos(f * 0.021)) +
        'px ' +
        y +
        'px,' +
        (purple ? '#3b377d' : '#104666') +
        ' 0%,transparent 97%),radial-gradient(ellipse at 88% 85%,#211b53,transparent 61%),linear-gradient(119deg,#040612,#0a1126 56%,#0d142e)',
    }}
  >
    {children}
  </AbsoluteFill>
);

const Title = ({
  t,
  line1,
  line2,
  note,
  size = 121,
}: {
  t: number;
  line1: string;
  line2: string;
  note: ReactNode;
  size?: number;
}) => (
  <div
    style={{ ...at(127, 300), fontWeight: 700, fontSize: size, letterSpacing: -5, lineHeight: 1.21 }}
  >
    {[line1, line2].map((s, i) => (
      <div key={i} style={{ overflow: 'hidden', paddingBottom: 7 }}>
        <div
          style={{
            width: 'max-content',
            paddingRight: 10,
            ...(i === 1 ? shine : {}),
            transform: move(0, (1 - out((t - i * 5) / 23)) * size * 1.32),
          }}
        >
          {s}
        </div>
      </div>
    ))}
    <div
      style={{
        ...reveal(t - 11),
        marginTop: 41,
        fontWeight: 500,
        letterSpacing: 0,
        fontSize: 43,
        lineHeight: 1.56,
        color: dim,
      }}
    >
      {note}
    </div>
  </div>
);

const Intro = ({ f, cover = false }: { f: number; cover?: boolean }) => {
  const zoom = cover ? 0 : 1 - out(f / 44);
  const time = cover ? 54 : f;
  return (
    <Background f={time} x={1340 - 350 * zoom}>
      <div
        style={{
          ...at(0, 0),
          height: 1080,
          width: 1920,
          opacity: 0.86,
          maskImage: 'linear-gradient(90deg,transparent 15%,#0002 39%,black 62%)',
        }}
      >
        <Light f={time} y={635} depth={1.18} />
      </div>
      <div
        style={{
          ...at(803 - 392 * zoom, 3 + 9 * Math.sin(time * 0.063)),
          width: 1090,
          height: 1090,
          transform: scale(1 + zoom * 0.31),
        }}
      >
        <Headphones time={time} cover={cover} />
      </div>
      <div style={{ opacity: out((time - 9) / 19) }}>{brand(time)}</div>
      {cover ? (
        <div
          style={{
            ...at(119, 305),
            fontSize: 142,
            lineHeight: 1.28,
            letterSpacing: -7,
            fontWeight: 700,
          }}
        >
          <div>手机 + 电脑</div>
          <div style={{ ...shine, fontSize: 117, letterSpacing: -5 }}>一副耳机同时听</div>
          <div style={{ marginTop: 53, fontSize: 42, letterSpacing: 2, color: dim }}>
            免费开源　·　Android × Windows
          </div>
        </div>
      ) : (
        <Title t={time - 10} line1="一副耳机" line2="两路声音" size={152} note="手机和电脑，同时听。" />
      )}
    </Background>
  );
};

const Halo = ({ x, y, t }: { x: number; y: number; t: number }) => {
  const p = out(t / 35);
  return (
    <div
      style={{
        ...at(x - 88, y - 88),
        width: 176,
        height: 176,
        borderRadius: '50%',
        background: '#42ecd374',
        border: '6px solid #03b99f',
        transform: scale(0.09 + p),
        opacity: t < 0 ? 0 : 1 - p,
      }}
    />
  );
};
const Pair = ({ f, t }: { f: number; t: number }) => {
  const p = out(t / 39),
    tilt = 1 - smooth((t - 8) / 96);
  return (
    <Background f={f} x={1275} purple>
      <div style={{ opacity: 0.6 }}>
        <Light f={f} y={999} depth={0.65} />
      </div>
      <Title
        t={t}
        line1="把手机声音"
        line2="送到电脑"
        note={
          <>
            连入同一局域网
            <br />
            授权 Shizuku，扫码配对
          </>
        }
      />
      <div
        style={{
          ...at(992 + 430 * (1 - p), 82 + Math.sin(t * 0.052) * 11),
          width: 724,
          height: 1470,
          background: 'linear-gradient(95deg,#b7ccf5,#39476d 24%,#edf4ff 63%,#444768 94%,#adb7e2)',
          boxShadow: '-10px 36px 100px #010318a1, 0 0 2px 1px #a5acc9',
          borderRadius: 105,
          padding: 7,
          transformOrigin: '50% 34%',
          transform:
            'perspective(2200px) rotateY(' +
            (-24 * tilt - 3) +
            'deg) rotateX(6deg) rotateZ(' +
            (8 * tilt - 3) +
            'deg)' +
            scale(0.9 + 0.16 * p + 0.08 * smooth((t - 50) / 95)),
          opacity: out(t / 17),
        }}
      >
        <div
          style={{
            overflow: 'hidden',
            border: '18px solid #060812',
            background: 'white',
            position: 'relative',
            borderRadius: 99,
            width: '100%',
            height: '100%',
          }}
        >
          <Img src={staticFile('phone.png')} style={{ ...at(0, -556 + 20 * (1 - p)), width: '100%' }} />
          <Halo x={368} y={227} t={t - 60} />
          <Halo x={368} y={227} t={t - 108} />
        </div>
      </div>
      {brand(f)}
    </Background>
  );
};

const Mixer = ({ f, t }: { f: number; t: number }) => {
  const p = out(t / 44),
    s = smooth((t - 33) / 39) * (1 - smooth((t - 114) / 33));
  return (
    <Background f={f}>
      <div style={{ opacity: 0.6 }}>
        <Light f={f} y={943} depth={0.43} />
      </div>
      <Title
        t={t}
        line1="一起听"
        line2="分开调"
        size={134}
        note={
          <>
            输出跟随 Windows
            <br />
            单独调节手机音量
          </>
        }
      />
      <div
        style={{
          ...at(908 + 510 * (1 - p) - 25 * s, 245 - 95 * s),
          opacity: out(t / 17),
          transform:
            'perspective(2350px) rotateY(' +
            (-25 + 16 * p + 7 * s) +
            'deg) rotateX(' +
            (5 - 4 * s) +
            'deg) rotateZ(' +
            (-3 + 2 * s) +
            'deg)' +
            scale(1.08 + 0.095 * p + 0.152 * s),
        }}
      >
        <Screen time={t * 1.04} />
      </div>
      {brand(f)}
    </Background>
  );
};
const Modes = ({ f, t }: { f: number; t: number }) => {
  const i = Math.floor(t / 55) % 3,
    local = t % 55;
  const colors = [cyan, '#96beff', '#ceb0ff'];
  return (
    <Background f={f} purple={i === 2}>
      <Light
        f={f}
        depth={0}
        ring={0.7 + 0.3 * out(t / 31) + 0.025 * (1 - out(local / 16))}
        accent={i}
      />
      {brand(f)}
      <div style={{ ...at(134, 239), ...reveal(t) }}>
        <div style={{ fontWeight: 600, fontSize: 43, letterSpacing: 1, color: dim, marginBottom: 28 }}>
          三种传输模式
        </div>
        {['低延迟', '高保真', '弱网'].map((v, k) => {
          const a = k === i ? out(local / 12) : k === i - 1 ? 1 - out(local / 12) : 0;
          return (
            <div
              key={v}
              style={{
                display: 'flex',
                alignItems: 'center',
                height: 166,
                gap: 32,
                transformOrigin: 'left',
                transform: move(18 * a, 0) + scale(0.76 + 0.24 * a),
                opacity: 0.35 + 0.65 * a,
              }}
            >
              <span style={{ ...tag, color: colors[k], fontSize: 45 }}>0{k + 1}</span>
              <span
                style={{
                  fontSize: 127,
                  fontWeight: 700,
                  color: k === i ? colors[k] : white,
                  letterSpacing: -5,
                }}
              >
                {v}
              </span>
            </div>
          );
        })}
      </div>
      <div style={{ ...at(1100, 442), width: 520, textAlign: 'center', ...reveal(local + 3) }}>
        <div style={{ fontSize: 84, letterSpacing: -3, fontWeight: 650, lineHeight: 1.27 }}>
          {['更快响应', '减少断续', '节省带宽'][i]}
        </div>
        <div style={{ fontSize: 36, color: colors[i], fontWeight: 600, marginTop: 19 }}>
          {i === 2 ? 'Opus  ·  128 kbps' : 'PCM  ·  48 kHz'}
        </div>
      </div>
    </Background>
  );
};
const Tray = ({ f, t }: { f: number; t: number }) => {
  const s = smooth((t - 30) / 26),
    leave = smooth((t - 118) / 17);
  return (
    <Background f={f} purple>
      <div
        style={{
          width: 1920,
          height: 1080,
          maskImage: 'linear-gradient(90deg,transparent 33%,black 59%)',
        }}
      >
        <Light f={f} y={553} depth={0.26 + s * 0.7} />
      </div>
      <div style={{ opacity: 1 - leave, transform: move(-90 * leave, 0) }}>
        <Title
          t={t}
          line1="关掉窗口"
          line2="声音继续"
          size={126}
          note={
            <>
              收进系统托盘
              <br />
              双击图标，随时回来
            </>
          }
        />
      </div>
      <div
        style={{
          ...at(952, 237),
          opacity: (1 - s) * out(t / 13),
          transform: scale((0.84 + 0.24 * out(t / 19)) * (1 - s)) + ' rotateZ(' + s * 6 + 'deg)',
        }}
      >
        <Screen animate={false} />
        <Halo x={773} y={20} t={t - 21} />
      </div>
      <div
        style={{
          ...at(1204, 385),
          opacity: s,
          transform:
            scale(0.32 + 0.68 * out((t - 42) / 23) + 0.05 * power(f)) +
            ' rotate(' +
            (7 * (1 - s) - 6) +
            'deg)',
        }}
      >
        {mark(f, 299, true)}
      </div>
      {brand(f)}
    </Background>
  );
};
const End = ({ f, t }: { f: number; t: number }) => {
  const p = smooth(t / 33);
  return (
    <Background f={f} x={1370 - 410 * p} y={525 - 125 * p}>
      <div
        style={{
          width: 1920,
          height: 1080,
          opacity: 0.92,
          maskImage: 'radial-gradient(ellipse 975px 550px at 50% 48%,transparent 44%,#000)',
        }}
      >
        <Light f={f} y={553 + 324 * p} depth={0.84} />
      </div>
      <div
        style={{
          ...at(875, 211),
          transform:
            move(404 * (1 - p), 171 * (1 - p)) +
            scale(1.76 - 0.76 * p) +
            ' rotate(' +
            -6 * (1 - p) +
            'deg)',
        }}
      >
        {mark(f, 170, t < 92)}
      </div>
      <div
        style={{
          ...at(0, 373),
          width: 1920,
          textAlign: 'center',
          fontFamily: 'Segoe UI',
          fontSize: 172,
          letterSpacing: -9,
          fontWeight: 650,
          ...reveal(t - 22),
        }}
      >
        <span
          style={{
            background: 'linear-gradient(116deg,#fff 32%,#e9fcff 56%,#c6d5ff)',
            backgroundClip: 'text',
            color: 'transparent',
          }}
        >
          AudioBridge
        </span>
      </div>
      <div
        style={{
          ...at(0, 637),
          width: 1920,
          textAlign: 'center',
          fontSize: 50,
          fontWeight: 500,
          letterSpacing: 5,
          ...reveal(t - 30),
        }}
      >
        一副耳机，两路声音
      </div>
      <div
        style={{
          ...at(0, 754),
          textAlign: 'center',
          width: 1920,
          ...reveal(t - 37),
          fontFamily: 'Segoe UI,Microsoft YaHei',
          color: '#c2d6ef',
          fontSize: 31,
          letterSpacing: 1,
        }}
      >
        Android 12+　·　Shizuku v13　·　Windows x64　·　MIT 开源
      </div>
    </Background>
  );
};

const start = [0, 135, 285, 450, 615, 750, 900];
const Shot = ({ i }: { i: number }) => {
  const t = useCurrentFrame() / 2,
    f = t + start[i],
    Scene = [Intro, Pair, Mixer, Modes, Tray, End][i];
  const exit = i < 4 ? smooth((f - start[i + 1] + 12) / 12) : 0;
  return (
    <AbsoluteFill style={{ transform: scale(1 + exit * 0.085) }}>
      <Scene f={f} t={t} />
    </AbsoluteFill>
  );
};
const Film = () => {
  const f = useCurrentFrame() / 2;
  return (
    <AbsoluteFill style={stage}>
      <Audio src={staticFile('theme.mp3')} volume={(x) => Math.min(1, (1800 - x) / 32)} />
      {[0, 1, 2, 3, 4, 5].map((i) => (
        <Sequence key={i} from={start[i] * 2} durationInFrames={(start[i + 1] - start[i]) * 2}>
          <Shot i={i} />
        </Sequence>
      ))}
      {start.slice(1, 5).map((s) => {
        const t = f - s;
        if (Math.abs(t) > 12) return null;
        return (
          <AbsoluteFill
            key={s}
            style={{
              transform: move((-3900 * t) / 12, 0) + ' skewX(-22deg)',
              background:
                'linear-gradient(95deg,transparent,#5f67eb55 16%,#434cc4 28%,#0c1c50 45%,#33829d 60%,#92f5ff 64%,#433498 69%,transparent)',
              width: 5400,
              left: -1740,
              opacity: 1 - Math.abs(t) * 0.012,
              filter: 'blur(23px)',
            }}
          />
        );
      })}
      <AbsoluteFill style={{ background: '#030415', opacity: smooth((f - 887) / 13) }} />
    </AbsoluteFill>
  );
};
const Cover = () => (
  <AbsoluteFill style={stage}>
    <Intro f={54} cover />
  </AbsoluteFill>
);
const Compact = () => (
  <AbsoluteFill style={stage}>
    <Background f={60} x={1020}>
      <div
        style={{
          ...at(0, 0),
          height: 1080,
          width: 1440,
          opacity: 0.75,
          maskImage: 'linear-gradient(90deg,transparent 10%,#0002 32%,black 62%)',
        }}
      >
        <Light f={54} y={618} depth={1.05} />
      </div>
      <div style={{ ...at(602, 108), width: 847, height: 847 }}>
        <Headphones time={54} cover />
      </div>
      <div
        style={{
          ...at(84, 112),
          fontFamily: 'Segoe UI',
          display: 'flex',
          alignItems: 'center',
          gap: 16,
          letterSpacing: -2,
          fontSize: 48,
          fontWeight: 600,
        }}
      >
        {mark(54, 62)}AudioBridge
      </div>
      <div style={{ ...at(77, 316), fontWeight: 700, lineHeight: 1.27, letterSpacing: -5 }}>
        <div style={{ fontSize: 123 }}>手机 + 电脑</div>
        <div style={{ ...shine, fontSize: 94 }}>一副耳机同时听</div>
        <div style={{ marginTop: 65, fontSize: 39, color: dim, letterSpacing: 0 }}>
          免费开源　·　Android × Windows
        </div>
      </div>
    </Background>
  </AbsoluteFill>
);
registerRoot(() => (
  <>
    <Composition
      id="Compact"
      component={Compact}
      durationInFrames={1}
      fps={60}
      width={1440}
      height={1080}
    />
    <Composition
      id="Bili"
      component={Film}
      durationInFrames={1800}
      fps={60}
      width={1920}
      height={1080}
    />
    <Composition
      id="Cover"
      component={Cover}
      durationInFrames={1}
      fps={60}
      width={1920}
      height={1080}
    />
  </>
));
