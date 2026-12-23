// Boru lazer modeli (Models3D/boru-lazer.glb): düğümleri makine değerleriyle sürer.
// Hesap, KNET Dijital Fabrika'nın C# koduyla aynıdır (Factory.FollowTubePlc, TubeLaser3D.Update).
// GLB metre ve +Y yukarı; kesim düzlemi x = 0, boru ekseni y = 1.05. Makine değerleri mm ve derece.

import { AdditiveBlending, Mesh, MeshBasicMaterial, PointLight, SphereGeometry } from '../lib/three/three.bundle.min.js';

const AXIS = 1.05;
const SUPPORT_X = [-3000, -2000, -1000, 0, 1000];             // desteklerin fabrikadaki X'i, mm
const NODES = ['ArkaAyna', 'ArkaAyna_Halka', 'OnAyna_Halka', 'Kafa', 'LazerIsini', 'Boru', 'Profil', 'Parca_Boru', 'Parca_Profil',
    'Destek_1', 'Destek_2', 'Destek_3', 'Destek_4', 'Destek_5'];
const STEPS = {
    0: 'Hazır', 20: 'Ham malzeme alınıyor', 25: 'Parça boşaltılıyor', 30: 'Sürülüyor', 40: 'Kesiyor',
    64: 'Kuyruk atılıyor', 66: 'Ayna geri dönüyor'
};
const MATERIALS = { 1: 'Boru Ø100', 2: 'Profil 100x100' };
const clamp = (v, lo, hi) => Math.min(Math.max(v, lo), hi);
const smooth = u => u * u * (3 - 2 * u);
const rad = d => d * Math.PI / 180;

export const views = [
    { name: 'Genel', position: [5.4, 3.5, 7.0], target: [-1.6, 0.6, 0] },
    { name: 'Kesim', position: [0.75, 1.6, 1.75], target: [0.02, 1.12, 0] },
    { name: 'Ayna', position: [-2.4, 2.9, 3.6], target: [-4.6, 0.95, 0] }
];

export function create(root) {
    const n = {};
    for (const name of NODES) {
        n[name] = root.getObjectByName(name);
        if (!n[name]) throw new Error(`3D modelde parça yok: ${name}`);
    }
    for (const name of ['LazerIsini', 'Boru', 'Profil', 'Parca_Boru', 'Parca_Profil']) n[name].visible = false;

    // Nozul ile boru arasındaki ışın 1 mm; kesim uzaktan da görülsün diye nozul ucunda parlama gösterilir.
    const glow = new PointLight(0xffa040, 0, 1.2);
    for (const [radius, color, opacity] of [[0.009, 0xffffff, 1], [0.022, 0xffb050, 0.55], [0.05, 0xff7a20, 0.2]])
        glow.add(new Mesh(new SphereGeometry(radius, 16, 12),
            new MeshBasicMaterial({ color, opacity, transparent: true, depthWrite: false, blending: AdditiveBlending })));
    n.Kafa.add(glow);

    let step = null, stepAt = 0, seen = null, piece = null;

    const isRunning = v => v.chan === undefined || (v.chan & 1) !== 0;

    /** Oynatma yeni bir okumaya ulaştı: adım başlangıcı ve yeni parça buradan anlaşılır. */
    function onSample(v, ts) {
        const s = Math.round(v.step), count = Math.round(v.count);
        if (s !== step) { step = s; stepAt = ts; }
        if (seen === null) seen = count;                        // ilk okuma: eski parçaları canlandırma
        if (count < seen) { seen = 0; piece = null; }           // program yeniden başladı
        if (count === seen + 1) piece = { material: Math.round(v.material), length: v.partLength, at: ts };
        seen = count;
    }

    function pose(v, t) {
        const x = clamp(v.x, -100, 5800), material = Math.round(v.material), length = v.remaining;
        const hasTube = material === 1 || material === 2, spin = hasTube ? rad(v.a) : 0;
        n.ArkaAyna.position.x = (x - 6650) / 1000;
        n.ArkaAyna_Halka.rotation.x = n.OnAyna_Halka.rotation.x = spin;
        n.Kafa.position.y = AXIS + clamp(v.z, 0, 350) / 1000;
        n.Kafa.position.z = -clamp(v.y, -200, 200) / 1000;
        const cutting = Math.round(v.laser) === 1 && isRunning(v);
        n.LazerIsini.visible = glow.visible = cutting;
        glow.intensity = cutting ? 1.6 + 0.5 * Math.sin(t / 37) : 0;

        n.Boru.visible = material === 1;
        n.Profil.visible = material === 2;
        if (hasTube) {
            const seconds = (t - stepAt) / 1000;
            const e = step === 20 ? smooth(clamp(seconds / 2.5, 0, 1)) : 1;         // 20: raftan ayna eksenine
            let front = step === 20 ? -50 : v.x + length - 6590, fall = 0;          // ön ucun kesim çizgisine uzaklığı, mm
            if (step === 64) {                                                      // 64: kuyruk öne kayar, sonra düşer
                const u = clamp(seconds / 1.6, 0, 1);
                front += (length + 80) * Math.min(u / 0.6, 1);
                fall = Math.max(0, (u - 0.6) / 0.4);
            }
            const tube = material === 1 ? n.Boru : n.Profil;
            tube.scale.x = Math.max(length, 1) / 1000;
            tube.rotation.x = spin;
            tube.position.set(front / 1000, (1000 + 50 * e + 60 * Math.sin(e * Math.PI) - 700 * fall * fall) / 1000, -0.95 * (1 - e));
        }

        // Kesilen parça: 1.6 s makaralarda ileri, 1.2 s boşaltma koluna; sonraki parçaya kadar orada kalır.
        n.Parca_Boru.visible = piece?.material === 1;
        n.Parca_Profil.visible = piece?.material === 2;
        if (piece) {
            const age = (t - piece.at) / 1000, half = piece.length / 2000;
            const u = smooth(clamp(age / 1.6, 0, 1)), w = smooth(clamp((age - 1.6) / 1.2, 0, 1));
            const part = piece.material === 2 ? n.Parca_Profil : n.Parca_Boru;
            part.scale.x = piece.length / 1000;
            part.position.set(2 * half + (2.4 - half) * u, AXIS - 0.15 * w, 0.75 * w);
        }

        SUPPORT_X.forEach((sx, i) => {                          // destek, ayna yaklaşırken iner
            const gap = sx - (x - 3750) - 200;
            n[`Destek_${i + 1}`].position.y = -0.38 * (hasTube ? clamp(1 - gap / 250, 0, 1) : 1);
        });
    }

    /** 3D'nin altındaki bilgi satırı; görüntüyle aynı ana aittir. */
    function info(v) {
        const number = (value, digits, unit) => `${value.toLocaleString('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits })} ${unit}`;
        const s = Math.round(v.step);
        return [
            ['Durum', isRunning(v) ? STEPS[s] ?? `Adım ${s}` : 'Program çalışmıyor'],
            ['Malzeme', MATERIALS[Math.round(v.material)] ?? 'Yok'],
            ['Parça', `${Math.round(v.cut)} / ${Math.round(v.total)}`],
            ['Kalan boy', number(v.remaining, 0, 'mm')],
            ['Lazer', Math.round(v.laser) === 1 && isRunning(v) ? 'AÇIK' : 'Kapalı'],
            ['X1', number(v.x, 1, 'mm')],
            ['Z1', number(v.z, 1, 'mm')],
            ['A1', number(((v.a % 360) + 360) % 360, 1, '°')]
        ];
    }

    return { onSample, pose, info };
}
