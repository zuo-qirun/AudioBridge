import type { CSSProperties, ReactNode } from 'react';
import { AbsoluteFill, Audio, Composition, Img, Sequence, staticFile, useCurrentFrame } from 'remotion';
import { Headset } from './Headset';
import { levels } from './levels';

const ink = '#062421',
  mint = '#85ffcd',
  orange = '#ff9964',
  paper = '#f7f9ed';
const ease = (v: number) => 1 - (1 - Math.max(0, Math.min(1, v))) ** 4;
const at = (left: number, top: number): CSSProperties => ({ position: 'absolute', left, top });
const scale = (v: number) => 'scale(' + v + ')';
const shift = (x: number, y: number) => 'translate(' + x + 'px,' + y + 'px)';
const appear = (t: number): CSSProperties => ({
  opacity: ease(t / 16),
  transform: shift(0, 90 * (1 - ease(t / 26))),
});
const starts = [0, 120, 300, 480, 630, 750];
const Logo = ({ size = 60 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 60 60">
    <circle cx="30" cy="30" r="30" fill={mint} />
    {[6, 13, 20, 10, 5].map((h, i) => (
      <rect x={12 + 8 * i} y={30 - h} width="4" height={2 * h} rx="2" key={i} fill={ink} />
    ))}
  </svg>
);

const Wave = ({
  y,
  height,
  tone,
  phase = 0,
}: {
  y: number;
  height: number;
  tone: string;
  phase?: number;
}) => {
  const f = useCurrentFrame();
  return (
    <svg width="1920" height="850" style={at(0, y - 425)}>
      {Array.from({ length: 161 }, (_, i) => {
        const t = i * 0.096 - f * 0.067 + phase;
        const a = levels[Math.max(0, f - Math.round(Math.abs(80 - i) * 0.36))] ?? 0;
        const z = Math.sin(t) * 0.47 + Math.sin(2.2 * t) * 0.32 + Math.sin(i * 0.49 + f * 0.135) * 0.21;
        const h = 5 + height * (0.34 + a) * Math.abs(z);
        return <rect key={i} x={12 * i - 4} y={425 - h} width="8" height={h * 2} rx="4" fill={tone} />;
      })}
    </svg>
  );
};

const Copy = ({
  first,
  second,
  children,
  light = false,
  size = 126,
}: {
  first: string;
  second: string;
  children: ReactNode;
  light?: boolean;
  size?: number;
}) => {
  const f = useCurrentFrame() + (first === '一副耳机' ? 5 : 0);
  return (
    <div
      style={{ ...at(126, 318), fontWeight: 700, fontSize: size, letterSpacing: -5, lineHeight: 1.22 }}
    >
      <div style={appear(f)}>{first}</div>
      <div style={{ ...appear(f - 6), color: light ? '#00785c' : mint }}>{second}</div>
      <div
        style={{
          ...appear(f - 14),
          marginTop: 43,
          fontWeight: 500,
          fontSize: 39,
          letterSpacing: 0,
          lineHeight: 1.65,
        }}
      >
        {children}
      </div>
    </div>
  );
};

const Hero = () => {
  const f = useCurrentFrame();
  return (
    <>
      <div
        style={{
          ...at(998, 147 + 13 * Math.sin(f * 0.055)),
          transform: scale(0.82 + 0.18 * ease(f / 28) + 0.0004 * f),
        }}
      >
        <Headset />
      </div>
      <Copy first="一副耳机" second="两路声音" size={149}>
        手机和电脑，同时听。
      </Copy>
    </>
  );
};

const Pulse = ({ x, y, t }: { x: number; y: number; t: number }) => {
  const p = ease(t / 38);
  return (
    <div
      style={{
        ...at(x - 84, y - 84),
        width: 168,
        height: 168,
        borderRadius: '50%',
        opacity: t < 0 ? 0 : 1 - p,
        background: mint + '55',
        border: '7px solid #009c81',
        transform: scale(0.15 + p),
      }}
    />
  );
};

const Phone = () => {
  const f = useCurrentFrame();
  const enter = ease(f / 30);
  const tap = (f - 58) % 79;
  return (
    <>
      <Copy first="同一局域网" second="扫码配对" light>
        手机授权 Shizuku
        <br />
        电脑上点击「配对手机」
      </Copy>
      <div
        style={{
          ...at(1020, 62 + (1 - enter) * 750 + Math.sin(f * 0.045) * 9),
          width: 685,
          height: 956,
          overflow: 'hidden',
          background: paper,
          border: '19px solid #0b1c20',
          boxShadow: '0 0 0 5px #859c94,0 55px 85px #06482c42',
          borderRadius: 85,
          transform: 'rotate(' + (5 - 5 * enter) + 'deg)',
        }}
      >
        <Img src={staticFile('phone.png')} style={{ ...at(0, -520), width: '100%' }} />
        <Pulse x={471} y={236} t={tap} />
      </div>
    </>
  );
};

export const Screen = ({ animate = true, time }: { animate?: boolean; time?: number }) => {
  const frame = useCurrentFrame();
  const f = time ?? frame;
  const gain = 0.39 + 0.31 * ease((f - 56) / 56);
  return (
    <div
      style={{
        width: 812,
        overflow: 'hidden',
        borderRadius: 17,
        background: '#f3f3f3',
        boxShadow: '0 34px 75px #001e2544',
        paddingBottom: 18,
        position: 'relative',
      }}
    >
      {['window', 'route', 'gain'].map((name) => (
        <Img key={name} src={staticFile(name + '.png')} style={{ display: 'block', marginBottom: 9 }} />
      ))}
      <div
        style={{
          ...at(40, 249),
          background: '#fafafa',
          height: 9,
          width: 732,
          borderRadius: '0 0 12px 12px',
        }}
      />
      {animate && (
        <>
          <div style={{ ...at(33, 381), height: 95, width: 747, background: '#f3f3f3' }}>
            <div style={{ ...at(6, 57), width: 734, height: 6, borderRadius: 4, background: '#888' }}>
              <div style={{ background: '#0067bf', width: gain * 734, height: 6, borderRadius: 4 }} />
              <div
                style={{
                  ...at(gain * 734 - 15, -12),
                  height: 16,
                  width: 16,
                  borderRadius: '50%',
                  border: '7px solid white',
                  background: '#0067bf',
                  boxShadow: '0 1px 3px #2226',
                }}
              />
            </div>
          </div>
          <div
            style={{
              ...at(710, 383),
              width: 64,
              textAlign: 'right',
              background: '#f3f3f3',
              color: '#171717',
              fontSize: 21,
            }}
          >
            {Math.round(gain * 100)}%
          </div>
          <div style={{ ...at(35, 384), fontSize: 21, color: '#171717' }}>手机音量</div>
          <Pulse x={39 + 0.39 * 734} y={441} t={f - 55} />
          <svg
            width="40"
            height="51"
            viewBox="0 0 40 51"
            style={{
              ...at(39 + gain * 734, 445 + 85 * (1 - ease((f - 25) / 30))),
              opacity: ease((f - 25) / 14) * (1 - ease((f - 118) / 14)),
            }}
          >
            <path
              d="M3 3 L3 42 14 32 22 49 30 45 22 29 37 29Z"
              fill="#10201f"
              stroke="white"
              strokeWidth="2"
            />
          </svg>
        </>
      )}
    </div>
  );
};

const Desktop = () => {
  const f = useCurrentFrame();
  return (
    <>
      <Copy first="一起听" second="分开调">
        输出跟随 Windows 默认设备
        <br />
        单独调节手机音量
      </Copy>
      <div
        style={{
          ...at(1280 - 360 * ease(f / 29), 255),
          opacity: ease(f / 25),
          transform: scale(1.09 + f * 0.00028),
        }}
      >
        <Screen />
      </div>
    </>
  );
};

const Modes = () => {
  const f = useCurrentFrame();
  const index = Math.min(2, Math.floor(f / 50));
  const phase = f % 50;
  return (
    <>
      <div
        style={{
          ...at(0, 225),
          width: 1920,
          textAlign: 'center',
          fontSize: 50,
          fontWeight: 600,
          ...appear(f),
        }}
      >
        三种模式，按需选择
      </div>
      <div style={{ ...at(0, 333), display: 'flex', width: 1920, justifyContent: 'center', gap: 75 }}>
        {['低延迟', '高保真', '弱网'].map((name, i) => (
          <div
            key={name}
            style={{
              fontWeight: 700,
              fontSize: 132,
              color: index === i ? mint : '#91aba5',
              transform: scale(i === index ? 0.85 + 0.19 * ease(phase / 16) : 0.78),
              letterSpacing: -6,
            }}
          >
            {name}
          </div>
        ))}
      </div>
      <div
        style={{
          ...at(0, 562),
          textAlign: 'center',
          width: 1920,
          fontSize: 47,
          color: paper,
          ...appear(phase + 2),
        }}
      >
        {
          [
            'PCM  48 kHz   ·   更小的初始缓冲',
            'PCM  48 kHz   ·   优先减少断续',
            'Opus  128 kbps   ·   节省带宽',
          ][index]
        }
      </div>
    </>
  );
};

const Tray = () => {
  const f = useCurrentFrame();
  const s = ease((f - 27) / 33);
  return (
    <>
      <Copy first="关掉窗口" second="声音继续" light>
        收进系统托盘，双击就能回来。
      </Copy>
      <div
        style={{
          ...at(1030 + 150 * s, 264 + 202 * s),
          transform: scale(0.95 - 0.9 * s),
          opacity: 1 - s * s,
        }}
      >
        <Screen animate={false} />
        <Pulse x={773} y={25} t={f - 20} />
      </div>
      <div
        style={{
          ...at(1175, 434),
          width: 492,
          height: 172,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-evenly',
          borderRadius: 48,
          background: ink,
          color: paper,
          boxShadow: '0 20px 60px #17493138',
          transform: scale(s),
          opacity: s,
          fontSize: 44,
        }}
      >
        <Logo size={89} />
        正在播放
        <div style={{ height: 90, display: 'flex', gap: 7, alignItems: 'center' }}>
          {[0, 1, 2, 3, 4].map((i) => (
            <div
              key={i}
              style={{
                width: 7,
                borderRadius: 6,
                background: mint,
                height: 39 + 29 * Math.sin(i + f * 0.29),
              }}
            />
          ))}
        </div>
      </div>
    </>
  );
};

const End = () => {
  const f = useCurrentFrame();
  return (
    <>
      <div
        style={{
          ...at(118, 292),
          fontSize: 166,
          fontFamily: 'Segoe UI, sans-serif',
          fontWeight: 700,
          letterSpacing: -9,
          ...appear(f),
        }}
      >
        AudioBridge
      </div>
      <div style={{ ...at(130, 552), fontSize: 49, color: mint, fontWeight: 700, ...appear(f - 5) }}>
        MIT 开源　·　免费下载
      </div>
      <div style={{ ...at(130, 649), fontSize: 38, ...appear(f - 8) }}>
        Android 12+　/　Shizuku v13　/　Windows x64
      </div>
      <div style={{ ...at(130, 893), fontSize: 38, fontFamily: 'Segoe UI', ...appear(f - 11) }}>
        github.com/zuo-qirun/AudioBridge
      </div>
      <div style={{ ...at(1289, 243), textAlign: 'center', ...appear(f) }}>
        <Img src={staticFile('get.png')} style={{ width: 492, display: 'block', borderRadius: 34 }} />
        <div style={{ fontSize: 37, marginTop: 29, fontWeight: 600 }}>扫码下载手机和电脑端</div>
      </div>
    </>
  );
};

const scenes = [Hero, Phone, Desktop, Modes, Tray, End];
const Film = () => {
  const f = useCurrentFrame();
  const scene = starts.filter((start) => f >= start).length - 1;
  const light = scene === 1 || scene === 4;
  const waveY = [550, 555, 575, 887, 546, 950][scene];
  const delta = Math.min(...starts.slice(1).map((s) => Math.abs(f - s)));
  return (
    <AbsoluteFill
      style={{
        fontFamily: 'Microsoft YaHei, sans-serif',
        color: light ? ink : paper,
        background: light
          ? 'radial-gradient(circle at 74% 50%,#94e4c9,#e4f7e8 50%,#f9f9eb)'
          : 'radial-gradient(circle at 74% 48%,#134a41 0%,#05241f 39%,#021714 78%)',
      }}
    >
      <Audio src={staticFile('theme.mp3')} volume={(x) => Math.min(1, (900 - x) / 16)} />
      <div
        style={{
          ...at(0, 0),
          width: 1920,
          height: 1080,
          opacity: scene === 3 ? 1 : scene === 5 ? 0.22 : light ? 0.42 : 0.69,
          maskImage: scene === 3 ? 'none' : 'linear-gradient(90deg,transparent 38%,#000 62%)',
        }}
      >
        <Wave y={waveY} height={scene === 3 ? 158 : 236} tone={light ? '#55cca2' : mint} />
        <Wave y={waveY} height={105} tone={light ? '#137b61' : orange} phase={2.7} />
      </div>
      <div
        style={{
          ...at(128, 89),
          display: 'flex',
          fontFamily: 'Segoe UI',
          gap: 16,
          alignItems: 'center',
          fontSize: 42,
          letterSpacing: -1,
          fontWeight: 650,
        }}
      >
        <Logo />
        {scene === 5 ? '' : 'AudioBridge'}
      </div>
      {scenes.map((Scene, i) => (
        <Sequence key={i} from={starts[i]} durationInFrames={(starts[i + 1] ?? 900) - starts[i]}>
          <Scene />
        </Sequence>
      ))}
      {delta < 10 && (
        <AbsoluteFill
          style={{
            background: mint,
            transform:
              shift(
                0,
                (f < starts[scene + 1] && starts[scene + 1] - f === delta ? 1 : -1) *
                  1230 *
                  (delta / 10) ** 1.7,
              ) + ' skewY(-4deg)',
          }}
        />
      )}
    </AbsoluteFill>
  );
};

export const Root = () => (
  <Composition
    id="Launch"
    component={Film}
    durationInFrames={900}
    fps={30}
    width={1920}
    height={1080}
  />
);
