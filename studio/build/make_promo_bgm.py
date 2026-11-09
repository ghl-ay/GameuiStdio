#!/usr/bin/env python3
"""合成宣传片的背景配乐。

不用随机噪声或单一正弦堆叠（听感像电流声），而是：
  - 一条 Am - F - C - G 的四和弦循环铺底
  - 每条和弦用三个正弦叠成柔和音垫，加缓慢 LFO 起伏
  - 高八度加一层稀疏琶音，制造"推进感"但不抢旁白
  - 轻微立体声展宽（左右声道相位差）+ 整体淡入淡出

输出 44.1kHz 立体声 WAV。

用法：
  python studio/build/make_promo_bgm.py <时长秒> <输出wav>
"""

from __future__ import annotations

import sys
import wave

import numpy as np

SR = 44100


def note(n: int) -> float:
    """MIDI 音高转频率。"""
    return 440.0 * (2 ** ((n - 69) / 12))


def envelope(n: int, attack: float, release: float) -> np.ndarray:
    """单音包络：快速起振 + 缓慢衰减，避免爆音。"""
    env = np.ones(n)
    a = int(SR * attack)
    r = int(SR * release)
    if a > 0:
        env[:a] = np.linspace(0, 1, a) ** 0.7
    if r > 0 and r < n:
        env[-r:] = np.linspace(1, 0, r) ** 1.6
    return env


def pad_chord(notes: list[int], dur: float, amp: float) -> np.ndarray:
    """柔和和弦音垫。每个音左右两声道略去相位差（detune），听起来更宽。"""
    n = int(SR * dur)
    t = np.arange(n) / SR
    left = np.zeros(n)
    right = np.zeros(n)
    for i, midi in enumerate(notes):
        f = note(midi)
        # 三个微失谐的正弦叠加，接近弦乐的"泛音厚度"
        for det, w in ((0.0, 1.0), (-0.0012, 0.55), (0.0012, 0.55)):
            left += w * np.sin(2 * np.pi * f * (1 + det) * t + i * 0.7)
            right += w * np.sin(2 * np.pi * f * (1 + det) * t + i * 0.7 + 0.35)
    env = envelope(n, 0.55, 0.85)
    # 极缓慢的音量呼吸
    breathe = 0.82 + 0.18 * np.sin(2 * np.pi * t / 7.3)
    return np.stack([left * env * breathe * amp, right * env * breathe * amp])


def pluck(midi: int, amp: float, dur: float = 1.4) -> np.ndarray:
    """短促的琶音单音，带轻微谐波。"""
    n = int(SR * dur)
    t = np.arange(n) / SR
    f = note(midi)
    sig = (np.sin(2 * np.pi * f * t) * 0.7 +
           np.sin(2 * np.pi * f * 2 * t) * 0.22 +
           np.sin(2 * np.pi * f * 3 * t) * 0.08)
    env = np.exp(-t * 3.4) * envelope(n, 0.004, 0.05)
    return np.stack([sig * env * amp, sig * env * amp * 0.94])


def build(duration: float) -> np.ndarray:
    n = int(SR * duration)
    out = np.zeros((n, 2))

    # Am - F - C - G，每和弦 4.8 秒
    progression = [
        ([57, 60, 64], 45),   # Am: A3 C4 E4，低音 A2
        ([53, 57, 60], 41),   # F : F3 A3 C4，低音 F2
        ([48, 52, 55], 36),   # C : C3 E3 G3，低音 C2
        ([55, 59, 62], 43),   # G : G3 B3 D4，低音 G2
    ]
    chord_len = 4.8

    pos = 0.0
    idx = 0
    while pos < duration:
        chord, bass_note = progression[idx % len(progression)]
        seg = pad_chord(chord, min(chord_len, duration - pos), 0.085)
        start = int(SR * pos)
        end = start + seg.shape[1]
        if end > n:
            seg = seg[:, : n - start]
            end = n
        out[start:end] += seg.T

        # 低音：单音铺底，增强厚度
        bass = pad_chord([bass_note - 12], min(chord_len, duration - pos), 0.075)
        bl = bass.shape[1]
        out[start:min(start + bl, n)] += bass[:, : min(bl, n - start)].T

        pos += chord_len
        idx += 1

    # 琶音：每 1.2 秒一个音，循环和弦音的高八度
    arp_notes = [69, 72, 76, 72, 65, 69, 72, 69, 60, 64, 67, 64, 67, 71, 74, 71]
    t = 0.9
    i = 0
    while t < duration - 1.0:
        p = pluck(arp_notes[i % len(arp_notes)], 0.030)
        start = int(SR * t)
        end = start + p.shape[1]
        if end > n:
            p = p[:, : n - start]
            end = n
        out[start:end] += p.T
        t += 1.2
        i += 1

    # 首尾淡入淡出
    fade_in = int(SR * 1.6)
    fade_out = int(SR * 2.6)
    out[:fade_in] *= np.linspace(0, 1, fade_in)[:, None] ** 1.2
    out[-fade_out:] *= np.linspace(1, 0, fade_out)[:, None] ** 1.4

    # 归一化到 -3dB 左右，给旁白留出空间
    peak = np.max(np.abs(out))
    if peak > 0:
        out = out / peak * 0.71
    return out


def write_wav(path: str, data: np.ndarray) -> None:
    pcm = np.clip(data, -1, 1)
    pcm = (pcm * 32767).astype(np.int16)
    with wave.open(path, "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())


def main() -> None:
    duration = float(sys.argv[1]) if len(sys.argv) > 1 else 45.0
    out = sys.argv[2] if len(sys.argv) > 2 else "bgm.wav"
    write_wav(out, build(duration))
    print(f"bgm: {out} ({duration:.1f}s)")


if __name__ == "__main__":
    main()
