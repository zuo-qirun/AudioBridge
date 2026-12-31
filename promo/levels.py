"""Rebuild the waveform envelope after changing the soundtrack."""
import array
import math
import subprocess
from pathlib import Path

samples = array.array('h', subprocess.check_output([
    'ffmpeg', '-v', 'error', '-i', 'public/theme.mp3', '-f', 's16le',
    '-ar', '12000', '-ac', '1', '-'
]))
frames = [samples[i:i+400] for i in range(0, len(samples), 400)]
energy = [math.sqrt(sum(x*x for x in frame)/len(frame)) for frame in frames]
peak = max(energy) or 1
levels = [round(x / peak, 3) for x in energy]
Path('src/levels.ts').write_text(f'export const levels = {levels};\n')
