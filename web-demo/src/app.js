import { buildSetupSteps } from './styles-catalog.js';
import { fetchLatestRelease } from './release-loader.js';

const reducedMotionQuery = window.matchMedia('(prefers-reduced-motion: reduce)');
const prefersReducedMotion = () => reducedMotionQuery.matches;

let currentRelease = null;
let currentSetupMode = 'installer';

const bgCanvas = document.getElementById('bgCanvas');
const lyricStageCanvas = document.getElementById('lyricStageCanvas');
const stagePlayToggle = document.getElementById('stagePlayToggle');
const setupStepsList = document.getElementById('setupStepsList');
const mobileMenuBtn = document.getElementById('mobileMenuBtn');
const mobileMenu = document.getElementById('mobileMenu');
const actionToast = document.getElementById('actionToast');
const actionToastText = document.getElementById('actionToastText');
const scrollProgressBar = document.getElementById('scrollProgressBar');

let toastTimer = null;
let toastAnim = null;

const activeListAnims = new WeakMap();
const segState = new WeakMap();
const downloadTimers = new WeakMap();

// Analytical damped spring curve (returns 0 -> ~1.04 -> 1)
function dampedSpring(dt, wn = 16, zeta = 0.7) {
  if (dt <= 0) return 0;
  if (dt > 1.2) return 1;
  const wd = wn * Math.sqrt(Math.max(0.01, 1 - zeta * zeta));
  return 1 - Math.exp(-zeta * wn * dt) * (Math.cos(wd * dt) + (zeta / Math.sqrt(1 - zeta * zeta)) * Math.sin(wd * dt));
}

function easeOutCubic(t) {
  const c = Math.max(0, Math.min(1, t));
  return 1 - Math.pow(1 - c, 3);
}

function easeInOutCubic(t) {
  const c = Math.max(0, Math.min(1, t));
  return c < 0.5 ? 4 * c * c * c : 1 - Math.pow(-2 * c + 2, 3) / 2;
}

// =========================================================================
// 1. Subtle Low-Opacity Floating Ambient Elements (Left/Right Margin Canvas)
// =========================================================================
function initAmbientCanvas() {
  if (!bgCanvas) return;
  const ctx = bgCanvas.getContext('2d');
  if (!ctx) return;

  let width = 0;
  let height = 0;
  let rafId = 0;
  let pointerX = 0;
  let pointerY = 0;
  let smoothX = 0;
  let smoothY = 0;

  const elements = [
    { kind: 'ring', rx: 0.09, ry: 0.24, size: 128, floatX: 18, floatY: 14, speed: 0.31, phase: 0.4, alpha: 0.14, color: '#3b82f6', depth: 1.0 },
    { kind: 'ring', rx: 0.91, ry: 0.22, size: 146, floatX: 20, floatY: 16, speed: 0.27, phase: 1.8, alpha: 0.13, color: '#60a5fa', depth: 0.9 },
    { kind: 'ring', rx: 0.89, ry: 0.78, size: 104, floatX: 16, floatY: 16, speed: 0.29, phase: 3.1, alpha: 0.12, color: '#2563eb', depth: 1.1 },
    { kind: 'ring', rx: 0.08, ry: 0.78, size: 92, floatX: 14, floatY: 16, speed: 0.33, phase: 4.5, alpha: 0.12, color: '#3b82f6', depth: 0.95 },

    { kind: 'tile', rx: 0.10, ry: 0.46, w: 118, h: 36, floatX: 14, floatY: 12, speed: 0.29, phase: 0.9, alpha: 0.13, color: '#60a5fa', depth: 1.0, label: '[00:24] sync' },
    { kind: 'tile', rx: 0.90, ry: 0.45, w: 118, h: 36, floatX: 14, floatY: 14, speed: 0.26, phase: 2.4, alpha: 0.13, color: '#3b82f6', depth: 1.1, label: '[01:18] pulse' },
    { kind: 'tile', rx: 0.11, ry: 0.68, w: 114, h: 34, floatX: 12, floatY: 12, speed: 0.28, phase: 4.0, alpha: 0.12, color: '#93c5fd', depth: 0.85, label: '32-band FFT' },
    { kind: 'tile', rx: 0.89, ry: 0.67, w: 112, h: 34, floatX: 12, floatY: 12, speed: 0.31, phase: 5.2, alpha: 0.12, color: '#60a5fa', depth: 0.95, label: '144 Hz SkSL' },

    { kind: 'bars', rx: 0.86, ry: 0.33, count: 5, floatX: 10, floatY: 10, speed: 0.32, phase: 0.7, alpha: 0.15, color: '#3b82f6', depth: 1.1 },
    { kind: 'bars', rx: 0.12, ry: 0.57, count: 5, floatX: 10, floatY: 10, speed: 0.29, phase: 2.9, alpha: 0.14, color: '#60a5fa', depth: 0.9 },

    { kind: 'diamond', rx: 0.18, ry: 0.16, size: 12, floatX: 10, floatY: 10, speed: 0.34, phase: 0.2, alpha: 0.16, color: '#60a5fa', depth: 1.3 },
    { kind: 'diamond', rx: 0.82, ry: 0.15, size: 11, floatX: 10, floatY: 10, speed: 0.30, phase: 2.1, alpha: 0.15, color: '#ffffff', depth: 1.1 },
    { kind: 'dot', rx: 0.17, ry: 0.30, size: 3, floatX: 10, floatY: 10, speed: 0.36, phase: 1.0, alpha: 0.2, color: '#60a5fa', depth: 1.4 },
    { kind: 'dot', rx: 0.82, ry: 0.38, size: 3, floatX: 10, floatY: 10, speed: 0.34, phase: 2.7, alpha: 0.18, color: '#ffffff', depth: 1.2 },
  ];

  function resize() {
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    width = window.innerWidth;
    height = window.innerHeight;
    bgCanvas.width = Math.floor(width * dpr);
    bgCanvas.height = Math.floor(height * dpr);
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  function drawFrame(tSeconds) {
    ctx.clearRect(0, 0, width, height);
    smoothX += (pointerX - smoothX) * 0.05;
    smoothY += (pointerY - smoothY) * 0.05;

    for (const el of elements) {
      const x = el.rx * width + Math.sin(tSeconds * el.speed + el.phase) * el.floatX + smoothX * 12 * el.depth;
      const y = el.ry * height + Math.cos(tSeconds * (el.speed * 0.85) + el.phase * 1.1) * el.floatY + smoothY * 9 * el.depth;

      ctx.save();
      ctx.globalAlpha = el.alpha;
      ctx.strokeStyle = el.color;
      ctx.fillStyle = el.color;
      ctx.lineWidth = 1.25;

      if (el.kind === 'ring') {
        ctx.beginPath();
        ctx.arc(x, y, el.size * 0.5, 0, Math.PI * 2);
        ctx.stroke();
        ctx.globalAlpha = el.alpha * 0.55;
        ctx.beginPath();
        ctx.arc(x, y, el.size * 0.34, tSeconds * 0.22 + el.phase, tSeconds * 0.22 + el.phase + Math.PI * 1.15);
        ctx.stroke();
      } else if (el.kind === 'tile') {
        ctx.translate(x, y);
        ctx.rotate(Math.sin(tSeconds * 0.2 + el.phase) * 0.04);
        ctx.beginPath();
        ctx.roundRect(-el.w / 2, -el.h / 2, el.w, el.h, 10);
        ctx.fillStyle = 'rgba(37, 99, 235, 0.2)';
        ctx.fill();
        ctx.stroke();
        ctx.globalAlpha = Math.min(0.26, el.alpha * 1.75);
        ctx.fillStyle = '#dbeafe';
        ctx.font = '500 11px "JetBrains Mono", monospace';
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText(el.label, 0, 0.5);
      } else if (el.kind === 'bars') {
        const barW = 4;
        const gap = 7;
        const totalW = el.count * barW + (el.count - 1) * gap;
        for (let i = 0; i < el.count; i++) {
          const h = 10 + Math.abs(Math.sin(tSeconds * 0.85 + el.phase + i * 0.7)) * 24;
          const bx = x - totalW / 2 + i * (barW + gap);
          ctx.beginPath();
          ctx.roundRect(bx, y - h / 2, barW, h, 2);
          ctx.fill();
        }
      } else if (el.kind === 'diamond') {
        ctx.translate(x, y);
        ctx.rotate(Math.PI / 4 + tSeconds * 0.1 * (el.phase % 2 > 1 ? 1 : -1));
        ctx.strokeRect(-el.size / 2, -el.size / 2, el.size, el.size);
      } else if (el.kind === 'dot') {
        ctx.beginPath();
        ctx.arc(x, y, el.size, 0, Math.PI * 2);
        ctx.fill();
      }
      ctx.restore();
    }
  }

  function tick(now) {
    if (document.hidden || prefersReducedMotion()) {
      rafId = 0;
      return;
    }
    drawFrame(now * 0.001);
    rafId = requestAnimationFrame(tick);
  }

  function start() {
    if (rafId) cancelAnimationFrame(rafId);
    resize();
    if (prefersReducedMotion()) {
      drawFrame(12.5);
      return;
    }
    rafId = requestAnimationFrame(tick);
  }

  window.addEventListener('resize', () => {
    resize();
    if (prefersReducedMotion()) drawFrame(12.5);
  });

  window.addEventListener(
    'pointermove',
    (e) => {
      if (prefersReducedMotion()) return;
      pointerX = (e.clientX / Math.max(1, width) - 0.5) * 2;
      pointerY = (e.clientY / Math.max(1, height) - 0.5) * 2;
    },
    { passive: true }
  );

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      if (rafId) {
        cancelAnimationFrame(rafId);
        rafId = 0;
      }
    } else {
      start();
    }
  });

  reducedMotionQuery.addEventListener('change', start);
  start();
}

// =========================================================================
// 2. Original LyricPulse Signature: Living Pulse Wave (60fps Retina Canvas)
// A continuous cobalt-blue beat-reactive pulse wave glides across pure black
// while crisp white lyrics ignite directly off illuminated nodes on the curve,
// sending quiet blue ripples and driving a live WASAPI-inspired beat meter.
// =========================================================================
function initLivingPulseWave() {
  if (!lyricStageCanvas) return;
  const ctx = lyricStageCanvas.getContext('2d');
  if (!ctx) return;

  const PHRASE_DURATION = 3.7;
  const PHRASES = [
    {
      timecode: '00:14',
      track: 'Midnight City — M83',
      words: ['Midnight', 'lights', 'across', 'the', 'glass'],
      waveSeed: 0.4,
    },
    {
      timecode: '00:18',
      track: 'Resonance — HOME',
      words: ['Every', 'word', 'rides', 'the', 'pulse'],
      waveSeed: 1.7,
    },
    {
      timecode: '00:22',
      track: 'Nightcall — Kavinsky',
      words: ['Floating', 'clean', 'over', 'your', 'screen'],
      waveSeed: 3.1,
    },
    {
      timecode: '00:26',
      track: 'Starlight — Muse',
      words: ['Built', 'for', 'music', 'in', 'motion'],
      waveSeed: 4.5,
    },
  ];
  const TOTAL_LOOP = PHRASES.length * PHRASE_DURATION;
  const STATIC_PREVIEW_TIME = PHRASE_DURATION + 2.05; // Phrase 2: "Every word rides the pulse" at "rides"

  let width = 0;
  let height = 0;
  let rafId = 0;
  let inViewport = true;
  let userPaused = prefersReducedMotion();
  let elapsed = userPaused ? STATIC_PREVIEW_TIME : 0.45;
  let lastFrameMs = 0;

  function syncToggleUI() {
    if (!stagePlayToggle) return;
    stagePlayToggle.setAttribute('aria-pressed', String(userPaused));
    stagePlayToggle.setAttribute(
      'aria-label',
      userPaused ? 'Play live pulse wave animation' : 'Pause live pulse wave animation'
    );
  }

  function resize() {
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const rect = lyricStageCanvas.getBoundingClientRect();
    width = Math.max(300, Math.round(rect.width));
    height = Math.max(260, Math.round(rect.height));
    lyricStageCanvas.width = Math.floor(width * dpr);
    lyricStageCanvas.height = Math.floor(height * dpr);
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  // Smooth organic spline wave elevation at normalized x in [0, 1]
  function waveYAt(p, globalT, seed, kickEnergy, baseY, ampScale) {
    const envelope = Math.sin(p * Math.PI);
    const primary = Math.sin(p * Math.PI * 2.4 + seed + globalT * 0.95) * (30 + kickEnergy * 18) * ampScale;
    const harmonic = Math.cos(p * Math.PI * 4.8 - globalT * 1.45 + seed * 1.3) * (10 + kickEnergy * 9) * ampScale;
    return baseY + (primary + harmonic) * (0.35 + 0.65 * envelope);
  }

  function renderFrame(t) {
    ctx.clearRect(0, 0, width, height);

    const isCompact = width < 560;
    const phraseIndex = Math.floor(t / PHRASE_DURATION) % PHRASES.length;
    const localT = t % PHRASE_DURATION;
    const phrase = PHRASES[phraseIndex];
    const wordCount = phrase.words.length;

    // Smooth phrase entrance and exit envelope
    let phraseAlpha = 1;
    let phraseLiftY = 0;
    if (localT < 0.36) {
      const k = easeOutCubic(localT / 0.36);
      phraseAlpha = k;
      phraseLiftY = (1 - k) * 10;
    } else if (localT > PHRASE_DURATION - 0.44) {
      const k = Math.max(0, (PHRASE_DURATION - localT) / 0.44);
      phraseAlpha = k;
      phraseLiftY = -(1 - k) * 10;
    }

    // Word beat timeline inside each 3.7s phrase
    const firstWordAt = 0.42;
    const wordInterval = 0.52;
    const lastWordAt = firstWordAt + (wordCount - 1) * wordInterval;

    // Compute instantaneous beat kick energy from the latest ignited word
    let beatKick = 0;
    let activeWordIdx = -1;
    for (let i = 0; i < wordCount; i++) {
      const wt = firstWordAt + i * wordInterval;
      const dt = localT - wt;
      if (dt >= 0) {
        activeWordIdx = i;
        beatKick = Math.max(beatKick, Math.exp(-dt * 5.8));
      }
    }

    const baseY = height * 0.54;
    const ampScale = isCompact ? 0.62 : 1;
    const padLeft = isCompact ? 18 : 68;
    const padRight = isCompact ? 18 : 68;
    const spanW = width - padLeft - padRight;

    // Node normalized positions along the wave (extra edge margin on mobile so first/last words stay crisp)
    const edgeInset = isCompact ? 0.14 : 0.11;
    const nodePs = phrase.words.map((_, i) => edgeInset + (i / (wordCount - 1)) * (1 - edgeInset * 2));

    // Compute smooth playhead progress p along [0, 1]
    let headP = 0;
    if (localT < firstWordAt) {
      headP = easeOutCubic(localT / firstWordAt) * nodePs[0];
    } else if (localT <= lastWordAt) {
      const segFloat = (localT - firstWordAt) / wordInterval;
      const segIdx = Math.min(wordCount - 2, Math.floor(segFloat));
      const segFrac = easeInOutCubic(segFloat - segIdx);
      headP = nodePs[segIdx] + (nodePs[segIdx + 1] - nodePs[segIdx]) * segFrac;
    } else {
      const tailFrac = easeOutCubic((localT - lastWordAt) / (PHRASE_DURATION - lastWordAt - 0.25));
      headP = nodePs[wordCount - 1] + (1 - nodePs[wordCount - 1]) * tailFrac;
    }
    headP = Math.max(0, Math.min(1, headP));

    // --- Top telemetry bar: quiet LRC timecode + track + 16-bar reactive pulse meter ---
    ctx.save();
    ctx.globalAlpha = 0.85 * phraseAlpha;
    const topY = isCompact ? 28 : 34;

    ctx.font = '500 12px "JetBrains Mono", monospace';
    ctx.textAlign = 'left';
    ctx.textBaseline = 'middle';
    ctx.fillStyle = '#60a5fa';
    const tcText = `[${phrase.timecode}]`;
    ctx.fillText(tcText, padLeft, topY);

    const tcW = ctx.measureText(tcText).width;
    ctx.font = '400 13px "DM Sans", system-ui, sans-serif';
    ctx.fillStyle = 'rgba(168, 179, 199, 0.78)';
    ctx.fillText(phrase.track, padLeft + tcW + 10, topY);

    // Quiet 16-bar live beat-synced WASAPI meter on top-right
    const barCount = isCompact ? 12 : 16;
    const barW = 3;
    const barGap = 4;
    const meterW = barCount * barW + (barCount - 1) * barGap;
    const meterX = width - padRight - meterW;
    for (let b = 0; b < barCount; b++) {
      const centerWeight = Math.sin(((b + 0.5) / barCount) * Math.PI);
      const waveOsc = 0.35 + 0.65 * Math.abs(Math.sin(t * 4.4 + b * 0.72 + phrase.waveSeed));
      const bh = 4 + (8 + beatKick * 14) * centerWeight * waveOsc;
      ctx.fillStyle = bh > 13 ? '#3b82f6' : 'rgba(147, 197, 253, 0.32)';
      ctx.beginPath();
      ctx.roundRect(meterX + b * (barW + barGap), topY - bh / 2, barW, bh, 1.5);
      ctx.fill();
    }
    ctx.restore();

    // --- 1. Echo Harmonic Wave (Background Ghost Curve) ---
    const samples = 110;
    ctx.save();
    ctx.beginPath();
    for (let i = 0; i <= samples; i++) {
      const p = i / samples;
      const px = padLeft + p * spanW;
      const py = waveYAt(p, t - 0.65, phrase.waveSeed + 0.9, beatKick * 0.45, baseY, ampScale * 0.72);
      if (i === 0) ctx.moveTo(px, py);
      else ctx.lineTo(px, py);
    }
    ctx.strokeStyle = 'rgba(59, 130, 246, 0.16)';
    ctx.lineWidth = 1.25;
    ctx.stroke();

    // --- 2. Full Unplayed Precision Guide Spline ---
    ctx.beginPath();
    for (let i = 0; i <= samples; i++) {
      const p = i / samples;
      const px = padLeft + p * spanW;
      const py = waveYAt(p, t, phrase.waveSeed, beatKick, baseY, ampScale);
      if (i === 0) ctx.moveTo(px, py);
      else ctx.lineTo(px, py);
    }
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.14)';
    ctx.lineWidth = 1.6;
    ctx.stroke();

    // --- 3. Illuminated Cobalt Pulse Trail (Up to Playhead) ---
    const headSamples = Math.max(2, Math.round(headP * samples));
    const trailGrad = ctx.createLinearGradient(padLeft, 0, padLeft + headP * spanW, 0);
    trailGrad.addColorStop(0, 'rgba(29, 78, 216, 0.35)');
    trailGrad.addColorStop(0.6, '#2563eb');
    trailGrad.addColorStop(1, '#60a5fa');

    // Soft optical halo along played curve
    ctx.beginPath();
    for (let i = 0; i <= headSamples; i++) {
      const p = Math.min(headP, i / samples);
      const px = padLeft + p * spanW;
      const py = waveYAt(p, t, phrase.waveSeed, beatKick, baseY, ampScale);
      if (i === 0) ctx.moveTo(px, py);
      else ctx.lineTo(px, py);
    }
    ctx.strokeStyle = 'rgba(37, 99, 235, 0.28)';
    ctx.lineWidth = 9;
    ctx.lineCap = 'round';
    ctx.stroke();

    // Sharp glowing cobalt core curve
    ctx.strokeStyle = trailGrad;
    ctx.lineWidth = 2.8;
    ctx.stroke();
    ctx.restore();

    // --- 4. Nodes, Expanding Beat Ripples, and Kinetic Ignited Words ---
    const activeFontSize = isCompact ? 17 : 27;
    const idleFontSize = isCompact ? 14 : 21;

    for (let i = 0; i < wordCount; i++) {
      const word = phrase.words[i];
      const p = nodePs[i];
      const nx = padLeft + p * spanW;
      const ny = waveYAt(p, t, phrase.waveSeed, beatKick, baseY, ampScale);
      const wordStart = firstWordAt + i * wordInterval;
      const wdt = localT - wordStart;
      const isLit = wdt >= 0;
      const isCurrent = i === activeWordIdx && localT <= lastWordAt + 0.7;

      // Alternate word placement cleanly above / below the wave
      const above = i % 2 === 0;
      const stemLen = isCompact ? 34 : 44;
      const labelOffsetY = above ? -(stemLen + 14) : stemLen + 20;

      // Expanding concentric cobalt ripple ring on ignition
      if (isLit && wdt < 0.85) {
        const rp = wdt / 0.85;
        const rRadius = 6 + easeOutCubic(rp) * (isCompact ? 32 : 46);
        const rAlpha = (1 - rp) * 0.58 * phraseAlpha;
        ctx.save();
        ctx.beginPath();
        ctx.arc(nx, ny, rRadius, 0, Math.PI * 2);
        ctx.strokeStyle = '#60a5fa';
        ctx.globalAlpha = rAlpha;
        ctx.lineWidth = 1.4;
        ctx.stroke();
        ctx.restore();
      }

      // Vertical precision hairline tether from wave node to word
      ctx.save();
      ctx.globalAlpha = (isLit ? (isCurrent ? 0.65 : 0.32) : 0.14) * phraseAlpha;
      ctx.strokeStyle = isLit ? '#60a5fa' : '#94a3b8';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(nx, ny + (above ? -7 : 7));
      ctx.lineTo(nx, ny + (above ? -stemLen + 4 : stemLen - 4));
      ctx.stroke();
      ctx.restore();

      // Node dot on the wave
      ctx.save();
      ctx.globalAlpha = phraseAlpha;
      if (isLit) {
        const nodeSpring = dampedSpring(wdt, 18, 0.68);
        const r = (isCurrent ? 5.8 : 4.2) * (0.7 + 0.3 * nodeSpring);
        ctx.beginPath();
        ctx.arc(nx, ny, r, 0, Math.PI * 2);
        ctx.fillStyle = isCurrent ? '#ffffff' : '#60a5fa';
        ctx.fill();
        if (isCurrent) {
          ctx.lineWidth = 2;
          ctx.strokeStyle = '#2563eb';
          ctx.stroke();
        }
      } else {
        ctx.beginPath();
        ctx.arc(nx, ny, 3, 0, Math.PI * 2);
        ctx.fillStyle = 'rgba(148, 163, 184, 0.34)';
        ctx.fill();
      }
      ctx.restore();

      // Word Typography (quiet preview before playhead -> bold kinetic ignition on beat)
      ctx.save();
      const ws = isLit ? dampedSpring(wdt, 17, 0.7) : 0;
      const wordScale = isLit ? 0.92 + 0.08 * ws : 1;
      const wordLift = isLit ? (1 - ws) * (above ? 8 : -8) : 0;
      const wordAlpha = isLit
        ? (isCurrent ? 1 : 0.78) * phraseAlpha
        : 0.28 * phraseAlpha;

      const fontSize = isLit ? (isCurrent ? activeFontSize : activeFontSize - 2) : idleFontSize;
      const fontWeight = isLit ? (isCurrent ? 600 : 500) : 400;

      ctx.font = `${fontWeight} ${fontSize}px "DM Sans", system-ui, sans-serif`;
      const tw = ctx.measureText(word).width;
      const safeMarginX = isCompact ? 12 : 48;
      const clampedX = Math.max(safeMarginX + tw / 2, Math.min(width - safeMarginX - tw / 2, nx));
      const rawY = ny + labelOffsetY + wordLift + phraseLiftY;
      const clampedY = Math.max(topY + 30, Math.min(height - 46, rawY));

      ctx.globalAlpha = wordAlpha;
      ctx.translate(clampedX, clampedY);
      ctx.scale(wordScale, wordScale);
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillStyle = isLit ? '#ffffff' : '#94a3b8';
      ctx.fillText(word, 0, 0);

      // Subtle cobalt underline bar beneath the actively sung word
      if (isCurrent) {
        const barProg = easeOutCubic(Math.min(1, wdt / 0.24));
        ctx.fillStyle = '#3b82f6';
        ctx.beginPath();
        ctx.roundRect((-tw * barProg) / 2, fontSize * 0.56, tw * barProg, 2.5, 1.25);
        ctx.fill();
      }
      ctx.restore();
    }

    // --- 5. Luminous Live Playhead Orb Gliding Along the Curve ---
    const hx = padLeft + headP * spanW;
    const hy = waveYAt(headP, t, phrase.waveSeed, beatKick, baseY, ampScale);

    ctx.save();
    ctx.globalAlpha = phraseAlpha;
    // Outer soft cobalt ring
    ctx.beginPath();
    ctx.arc(hx, hy, 12 + beatKick * 5, 0, Math.PI * 2);
    ctx.fillStyle = 'rgba(37, 99, 235, 0.26)';
    ctx.fill();
    // Bright white core orb
    ctx.beginPath();
    ctx.arc(hx, hy, 5.5, 0, Math.PI * 2);
    ctx.fillStyle = '#ffffff';
    ctx.fill();
    ctx.lineWidth = 2.2;
    ctx.strokeStyle = '#3b82f6';
    ctx.stroke();
    ctx.restore();

    // --- 6. Quiet Bottom Phrase Step Indicators (4 tiny hairline dashes) ---
    ctx.save();
    const dashW = 24;
    const dashGap = 8;
    const totalDashW = PHRASES.length * dashW + (PHRASES.length - 1) * dashGap;
    const dashStartX = (width - totalDashW) / 2;
    const dashY = height - 22;

    for (let pi = 0; pi < PHRASES.length; pi++) {
      const dx = dashStartX + pi * (dashW + dashGap);
      ctx.fillStyle = 'rgba(255, 255, 255, 0.14)';
      ctx.beginPath();
      ctx.roundRect(dx, dashY, dashW, 2.5, 1.25);
      ctx.fill();

      if (pi === phraseIndex) {
        const fillW = Math.max(3, dashW * Math.min(1, localT / PHRASE_DURATION));
        ctx.fillStyle = '#3b82f6';
        ctx.beginPath();
        ctx.roundRect(dx, dashY, fillW, 2.5, 1.25);
        ctx.fill();
      }
    }
    ctx.restore();
  }

  function tick(now) {
    if (document.hidden || !inViewport || userPaused) {
      rafId = 0;
      lastFrameMs = 0;
      return;
    }

    if (!lastFrameMs) lastFrameMs = now;
    const delta = Math.min(0.05, (now - lastFrameMs) / 1000);
    lastFrameMs = now;
    elapsed = (elapsed + delta) % TOTAL_LOOP;

    renderFrame(elapsed);
    rafId = requestAnimationFrame(tick);
  }

  function start() {
    if (rafId) cancelAnimationFrame(rafId);
    resize();
    syncToggleUI();

    if (userPaused) {
      renderFrame(elapsed);
      return;
    }
    lastFrameMs = 0;
    rafId = requestAnimationFrame(tick);
  }

  stagePlayToggle?.addEventListener('click', () => {
    userPaused = !userPaused;
    start();
  });

  if ('IntersectionObserver' in window) {
    const io = new IntersectionObserver(
      (entries) => {
        inViewport = entries[0]?.isIntersecting ?? true;
        if (inViewport && !userPaused && !document.hidden && !rafId) {
          lastFrameMs = 0;
          rafId = requestAnimationFrame(tick);
        }
      },
      { threshold: 0.05 }
    );
    io.observe(lyricStageCanvas);
  }

  window.addEventListener('resize', () => {
    resize();
    renderFrame(elapsed);
  });

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      if (rafId) {
        cancelAnimationFrame(rafId);
        rafId = 0;
      }
      lastFrameMs = 0;
    } else if (!userPaused && inViewport) {
      rafId = requestAnimationFrame(tick);
    }
  });

  reducedMotionQuery.addEventListener('change', () => {
    userPaused = prefersReducedMotion();
    if (userPaused) elapsed = STATIC_PREVIEW_TIME;
    start();
  });

  start();
  if (document.fonts && document.fonts.ready) {
    document.fonts.ready.then(() => {
      resize();
      renderFrame(elapsed);
    });
  }
}

function showToast(message) {
  if (!actionToast || !actionToastText) return;
  if (toastTimer) clearTimeout(toastTimer);
  if (toastAnim) toastAnim.cancel();

  actionToastText.textContent = message;
  actionToast.hidden = false;

  if (!prefersReducedMotion() && typeof actionToast.animate === 'function') {
    toastAnim = actionToast.animate(
      [
        { opacity: 0, transform: 'translateY(10px) scale(0.98)' },
        { opacity: 1, transform: 'translateY(0) scale(1)' },
      ],
      { duration: 220, easing: 'cubic-bezier(0.16, 1, 0.3, 1)', fill: 'forwards' }
    );
  }

  toastTimer = setTimeout(() => {
    if (!prefersReducedMotion() && typeof actionToast.animate === 'function') {
      toastAnim = actionToast.animate(
        [
          { opacity: 1, transform: 'translateY(0) scale(1)' },
          { opacity: 0, transform: 'translateY(6px) scale(0.98)' },
        ],
        { duration: 150, easing: 'cubic-bezier(0.4, 0, 1, 1)', fill: 'forwards' }
      );
      toastAnim.onfinish = () => {
        actionToast.hidden = true;
      };
    } else {
      actionToast.hidden = true;
    }
  }, 3200);
}

function animateListChildren(container, nodes) {
  const prev = activeListAnims.get(container);
  if (prev) prev.forEach((a) => a.cancel());
  if (prefersReducedMotion()) return;

  const anims = [];
  const cap = Math.min(nodes.length, 6);
  for (let i = 0; i < cap; i++) {
    const node = nodes[i];
    if (typeof node.animate !== 'function') continue;
    const anim = node.animate(
      [
        { opacity: 0, transform: 'translateY(6px)' },
        { opacity: 1, transform: 'translateY(0)' },
      ],
      {
        duration: 200,
        delay: i * 26,
        easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
        fill: 'backwards',
      }
    );
    anims.push(anim);
  }
  activeListAnims.set(container, anims);
}

function getInsetClipPath(track, btn) {
  const tw = track.clientWidth;
  const th = track.clientHeight;
  if (!tw || !th) return null;
  const top = Math.max(0, btn.offsetTop);
  const left = Math.max(0, btn.offsetLeft);
  const right = Math.max(0, tw - (left + btn.offsetWidth));
  const bottom = Math.max(0, th - (top + btn.offsetHeight));
  return `inset(${top}px ${right}px ${bottom}px ${left}px round 7px)`;
}

function positionSegIndicator(track, instant = false) {
  if (!track) return;
  const indicator = track.querySelector('.seg-indicator');
  const activeBtn = track.querySelector('.seg-btn.active');
  if (!indicator || !activeBtn) return;

  const nextClip = getInsetClipPath(track, activeBtn);
  if (!nextClip) return;

  const state = segState.get(track) || { clip: null, anim: null };
  if (state.anim) state.anim.cancel();

  track.classList.add('has-indicator');

  const duration = instant || !state.clip || prefersReducedMotion() ? 0 : 240;
  const fromClip = state.clip || nextClip;

  if (typeof indicator.animate === 'function') {
    state.anim = indicator.animate(
      [{ clipPath: fromClip }, { clipPath: nextClip }],
      {
        duration,
        easing: 'cubic-bezier(0.22, 1, 0.36, 1)',
        fill: 'forwards',
      }
    );
  }
  state.clip = nextClip;
  segState.set(track, state);
}

function syncAllSegIndicators(instant = true) {
  document.querySelectorAll('.seg-track').forEach((track) => {
    positionSegIndicator(track, instant);
  });
}

function renderSetupSteps(mode, animate = false) {
  if (!setupStepsList) return;
  currentSetupMode = mode;
  const setupMap = buildSetupSteps(currentRelease);
  const steps = setupMap[mode] || setupMap.installer;
  setupStepsList.replaceChildren();

  const created = [];
  for (const step of steps) {
    const li = document.createElement('li');
    li.className = 'setup-step';

    const code = document.createElement('span');
    code.className = 'step-code';
    code.textContent = step.code;

    const body = document.createElement('div');
    body.className = 'step-body';
    const title = document.createElement('strong');
    title.textContent = step.title;
    const desc = document.createElement('p');
    desc.textContent = step.body;
    body.append(title, desc);

    li.append(code, body);
    setupStepsList.appendChild(li);
    created.push(li);
  }

  if (animate) animateListChildren(setupStepsList, created);
}

function applyLatestRelease(release) {
  if (!release) return;
  currentRelease = release;

  if (release.exe) {
    const { name, sizeLabel, url } = release.exe;
    const label = `Windows .exe installer (${release.version}, ${sizeLabel})`;

    document.querySelectorAll('[data-release-asset="exe"]').forEach((link) => {
      link.setAttribute('href', url);
      link.setAttribute('download', name);
      link.dataset.downloadLabel = label;
    });

    document.querySelectorAll('[data-release-field="exe-hero-meta"]').forEach((el) => {
      el.textContent = `${release.version} · ${sizeLabel} · x64`;
    });

    document.querySelectorAll('[data-release-field="exe-name"]').forEach((el) => {
      el.textContent = name;
    });

    document.querySelectorAll('[data-release-field="exe-size"]').forEach((el) => {
      el.textContent = sizeLabel;
    });
  }

  if (release.zip) {
    const { name, sizeLabel, url } = release.zip;
    const label = `Windows portable .zip (${release.version}, ${sizeLabel})`;

    document.querySelectorAll('[data-release-asset="zip"]').forEach((link) => {
      link.setAttribute('href', url);
      link.setAttribute('download', name);
      link.dataset.downloadLabel = label;
    });

    document.querySelectorAll('[data-release-field="zip-badge"]').forEach((el) => {
      el.textContent = `${release.version} · ${sizeLabel}`;
    });

    document.querySelectorAll('[data-release-field="zip-name"]').forEach((el) => {
      el.textContent = name;
    });

    document.querySelectorAll('[data-release-field="zip-size"]').forEach((el) => {
      el.textContent = sizeLabel;
    });
  }

  if (release.htmlUrl) {
    document.querySelectorAll('[data-release-field="release-notes"]').forEach((link) => {
      link.setAttribute('href', release.htmlUrl);
    });
  }

  renderSetupSteps(currentSetupMode, false);
}

async function syncLatestRelease() {
  const release = await fetchLatestRelease();
  if (release) applyLatestRelease(release);
}

mobileMenuBtn?.addEventListener('click', () => {
  const isOpen = !mobileMenu.hidden;
  mobileMenu.hidden = isOpen;
  mobileMenuBtn.setAttribute('aria-expanded', String(!isOpen));
});

mobileMenu?.querySelectorAll('a').forEach((link) => {
  link.addEventListener('click', () => {
    mobileMenu.hidden = true;
    mobileMenuBtn?.setAttribute('aria-expanded', 'false');
  });
});

const setupTrack = document.getElementById('setupModePills');
setupTrack?.querySelectorAll('.seg-btn').forEach((btn) => {
  btn.addEventListener('click', () => {
    const mode = btn.dataset.mode || 'installer';
    setupTrack.querySelectorAll('.seg-btn').forEach((b) => {
      const active = b === btn;
      b.classList.toggle('active', active);
      b.setAttribute('aria-selected', String(active));
    });
    positionSegIndicator(setupTrack, false);
    renderSetupSteps(mode, true);
  });
});

document.querySelectorAll('#faqList .faq-trigger').forEach((trigger) => {
  trigger.addEventListener('click', () => {
    const item = trigger.closest('.faq-item');
    const answerWrap = trigger.nextElementSibling;
    const isExpanded = trigger.getAttribute('aria-expanded') === 'true';
    const nextExpanded = !isExpanded;

    trigger.setAttribute('aria-expanded', String(nextExpanded));
    item?.classList.toggle('is-open', nextExpanded);
    if (answerWrap) {
      if (nextExpanded) answerWrap.removeAttribute('inert');
      else answerWrap.setAttribute('inert', '');
    }
  });
});

document.querySelectorAll('[data-download-kind]').forEach((link) => {
  link.addEventListener('click', () => {
    const kind = link.dataset.downloadKind;
    const label = link.dataset.downloadLabel || 'LyricPulse download';
    showToast(`Starting ${label}…`);

    if (!link.classList.contains('dl-btn')) return;

    const prevTimer = downloadTimers.get(link);
    if (prevTimer) clearTimeout(prevTimer);

    const titleEl = link.querySelector('.dl-title');
    const defaultLabel = titleEl?.dataset.defaultLabel || titleEl?.textContent || '';

    link.classList.remove('is-downloading');
    void link.offsetWidth;
    link.classList.add('is-downloading');

    if (titleEl) {
      titleEl.textContent = kind === 'exe' ? 'Starting .exe…' : 'Starting .zip…';
    }

    const timer = setTimeout(() => {
      link.classList.remove('is-downloading');
      if (titleEl && defaultLabel) titleEl.textContent = defaultLabel;
    }, 2600);
    downloadTimers.set(link, timer);
  });
});

function setupScrollSpy() {
  const navLinks = Array.from(document.querySelectorAll('#primaryNav a[data-nav-section]'));
  const sections = navLinks
    .map((a) => document.getElementById(a.dataset.navSection))
    .filter(Boolean);

  if (!sections.length || !('IntersectionObserver' in window)) return;

  const setActive = (id) => {
    navLinks.forEach((a) => {
      if (id && a.dataset.navSection === id) a.setAttribute('aria-current', 'location');
      else a.removeAttribute('aria-current');
    });
  };

  const spy = new IntersectionObserver(
    (entries) => {
      if (window.scrollY < 140) {
        setActive(null);
        return;
      }
      const visible = entries
        .filter((e) => e.isIntersecting)
        .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top);
      if (visible.length > 0) setActive(visible[0].target.id);
    },
    { rootMargin: '-20% 0px -60% 0px', threshold: 0 }
  );

  sections.forEach((sec) => spy.observe(sec));

  window.addEventListener(
    'scroll',
    () => {
      if (window.scrollY < 140) setActive(null);
    },
    { passive: true }
  );
}

function setupScrollReveal() {
  const blocks = Array.from(document.querySelectorAll('.reveal-block'));
  if (!blocks.length || prefersReducedMotion() || !('IntersectionObserver' in window)) return;

  const reveal = (el) => {
    el.classList.remove('reveal-pending');
    el.classList.add('is-revealed');
  };

  const pending = [];
  for (const el of blocks) {
    if (el.getBoundingClientRect().top > window.innerHeight * 0.96) {
      el.classList.add('reveal-pending');
      pending.push(el);
    }
  }

  if (!pending.length) return;

  const observer = new IntersectionObserver(
    (entries) => {
      for (const entry of entries) {
        if (entry.isIntersecting) {
          reveal(entry.target);
          observer.unobserve(entry.target);
        }
      }
    },
    { rootMargin: '0px 0px -6% 0px', threshold: 0.05 }
  );

  pending.forEach((el) => observer.observe(el));

  window.addEventListener('hashchange', () => {
    pending.forEach(reveal);
    observer.disconnect();
  });
}

function setupScrollProgress() {
  if (!scrollProgressBar || prefersReducedMotion()) return;

  let rafPending = false;
  let barAnim = null;

  const updateBar = () => {
    rafPending = false;
    const max = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
    const ratio = Math.min(1, Math.max(0, window.scrollY / max));
    if (typeof scrollProgressBar.animate === 'function') {
      if (barAnim) barAnim.cancel();
      barAnim = scrollProgressBar.animate(
        [{ transform: `scaleX(${ratio})` }],
        { duration: 0, fill: 'forwards' }
      );
    }
  };

  window.addEventListener(
    'scroll',
    () => {
      if (!rafPending) {
        rafPending = true;
        requestAnimationFrame(updateBar);
      }
    },
    { passive: true }
  );
  updateBar();
}

initAmbientCanvas();
initLivingPulseWave();
renderSetupSteps('installer', false);
syncLatestRelease();
setupScrollSpy();
setupScrollReveal();
setupScrollProgress();

requestAnimationFrame(() => syncAllSegIndicators(true));
if (document.fonts && document.fonts.ready) {
  document.fonts.ready.then(() => syncAllSegIndicators(true));
}

let resizeTimer = null;
window.addEventListener('resize', () => {
  if (resizeTimer) clearTimeout(resizeTimer);
  resizeTimer = setTimeout(() => syncAllSegIndicators(true), 80);
});
