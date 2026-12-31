import { useCurrentFrame } from 'remotion';

const Cushion = ({ near }: { near: boolean }) => (
  <g
    transform={near ? 'translate(614 559) rotate(20)' : 'translate(174 551) rotate(-19) scale(-.9 .95)'}
  >
    <rect x="-40" y="-248" width="83" height="214" rx="35" fill="url(#alloy)" />
    <rect x="-21" y="-200" width="10" height="135" rx="5" fill="#1b3336" />
    <ellipse cx="29" rx="115" ry="165" fill="url(#rim)" stroke="#eaffff" strokeWidth="2" />
    <ellipse cx="-25" rx="112" ry="166" fill="url(#pad)" stroke="#364e50" strokeWidth="3" />
    {Array.from({ length: 56 }, (_, i) => {
      const t = (i - 28) * 0.052;
      return (
        <path
          key={i}
          d={[
            'M',
            -26 - 111 * Math.cos(t),
            163 * Math.sin(t),
            'l',
            13 + 7 * Math.cos(i ** 2),
            -4 * Math.sin(t),
          ].join(' ')}
          stroke="#142524"
          strokeWidth="1.8"
          opacity=".44"
        />
      );
    })}
    {near ? (
      <>
        <ellipse cx="32" rx="106" ry="155" fill="url(#alloy)" />
        <ellipse cx="48" rx="94" ry="145" fill="url(#rim)" stroke="#a9c8c4" strokeWidth="3" />
        <ellipse cx="58" rx="84" ry="136" fill="url(#shell)" stroke="#e8fff8" strokeWidth="2" />
        {[12, 29, 48, 24, 10].map((h, i) => (
          <rect key={i} x={29 + i * 14} y={-h} width="8" height={2 * h} rx="4" fill="#1a4948" />
        ))}
        <rect x="8" y="122" width="10" height="22" rx="5" fill="#042722" />
        <circle cx="17" cy="109" r="4" fill="#71ffd8" />
      </>
    ) : (
      <>
        <ellipse cx="-57" rx="64" ry="118" fill="#0c1b1d" stroke="#284243" strokeWidth="8" />
        <ellipse cx="-70" rx="45" ry="103" fill="#030b0e" />
      </>
    )}
  </g>
);

export const Headset = () => {
  const f = useCurrentFrame();
  return (
    <svg
      width="800"
      height="800"
      viewBox="0 0 800 800"
      style={{
        transform: 'rotate(' + (-13 + f * 0.042) + 'deg)',
        filter: 'drop-shadow(12px 51px 30px #00141188)',
      }}
    >
      <defs>
        {Object.entries({
          alloy: ['#93aeac', '#f9fff7', '#628985', '#456c68', '#90aaa6'],
          rim: ['#24383d', '#d0eee6', '#f7fffd', '#a3bdb9', '#254d49'],
          pad: ['#081919', '#13292e', '#445f60', '#16282c', '#030b0e'],
          shell: ['#faf9df', '#e1f6e9', '#cbe4d9', '#90b5b0', '#6b8f90'],
        }).map(([id, colors]) => (
          <linearGradient
            id={id}
            key={id}
            x2={id === 'alloy' ? '100%' : '40%'}
            y2={id === 'alloy' ? '0%' : '100%'}
          >
            {colors.map((v, i) => (
              <stop key={v} offset={i / 4} stopColor={v} />
            ))}
          </linearGradient>
        ))}
      </defs>
      <g strokeLinecap="round" fill="none">
        <path d="M112 445 C -12 -32 814 -38 685 438" stroke="url(#rim)" strokeWidth="59" />
        <path d="M119 368 C 93 24 685 8 674 382" stroke="url(#pad)" strokeWidth="71" />
        <path d="M91 305 C 118 -17 659 -25 702 285" stroke="url(#shell)" strokeWidth="43" />
        <path d="M73 275 C 136 -29 640 -32 714 250" stroke="#f7fff7" strokeWidth="4" />
      </g>
      <Cushion near={false} />
      <Cushion near />
    </svg>
  );
};
