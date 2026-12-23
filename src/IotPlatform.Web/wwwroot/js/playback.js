// Aralıklı gelen okumaları akıcı harekete çevirir.
// Görüntü cihazın okuma saatine göre biraz geriden oynatılır ve iki gerçek okumanın arası doldurulur.
// Son okumadan ileriye tahmin yürütülmez: 3D, makinenin gitmediği bir konumu göstermez.

const LINEAR = ['x', 'y', 'z'];

export class Playback {
    /** onSample(değerler, ts): oynatma bir okumaya ulaştığında bir kez çağrılır (adım/sayaç olayları için). */
    constructor(onSample) {
        this.onSample = onSample;
        this.interval = 1000;       // okumalar arası ortalama süre, ms
        this.offset = null;         // tarayıcı saati - cihaz saati (en hızlı gelen pakete göre)
        this.samples = [];
        this.played = -Infinity;
    }

    /** ts: cihazın okuma anı, arrival: paketin varışı (tarayıcı saati). */
    push(ts, arrival, v) {
        const last = this.samples.at(-1);
        if (last && ts <= last.ts) return;
        const offset = arrival - ts, gap = last ? ts - last.ts : 0;
        if (this.offset === null || gap > 10000 || this.offset - offset > 3000) {
            // İlk okuma, uzun kesinti ya da birikmiş verinin hızla boşalması: eski hareketi oynatmadan yeni konuma geç.
            this.samples = [];
            this.offset = offset;
        } else {
            this.offset = Math.min(offset, this.offset + 5);    // saat kaymasını yavaşça izler
            this.interval += (gap - this.interval) * 0.2;
        }
        this.samples.push({ ts, v });
        if (this.samples.length > 100) this.samples.shift();
    }

    /** Oynatma anı (cihaz saatiyle) ve o andaki değerler; veri yoksa null. */
    at(now) {
        const s = this.samples;
        if (s.length === 0) return null;
        const t = Math.max(s[0].ts, now - this.offset - Math.min(4000, this.interval * 1.3 + 600));
        let i = s.length - 1;
        while (i > 0 && s[i].ts > t) i--;
        for (const x of s.slice(0, i + 1))
            if (x.ts > this.played) { this.played = x.ts; this.onSample?.(x.v, x.ts); }

        const a = s[i], b = s[i + 1], v = { ...a.v };
        // Kalan boy değişirken eski ve yeni değer karıştırılmaz; okuma anında geçilir.
        if (b && a.v.remaining === b.v.remaining) {
            const k = (t - a.ts) / (b.ts - a.ts);
            for (const key of LINEAR) v[key] = a.v[key] + (b.v[key] - a.v[key]) * k;
            const turn = b.v.a - a.v.a - 360 * Math.round((b.v.a - a.v.a) / 360);    // 359 → 1 kısa yoldan
            v.a = a.v.a + turn * k;
        }
        return { t, v };
    }
}
