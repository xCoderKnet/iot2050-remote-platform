import * as THREE from '../../lib/three/three.bundle.min.js';
import { Playback } from '../../js/playback.js';
import * as tubeLaser from '../../js/boru-lazer.js';

const MODELS = { 'boru-lazer': tubeLaser };
const FRAME_MS = 1000 / 31;

export async function create(host, modelId, url, missing) {
    const part = name => host.querySelector(`[data-m3d="${name}"]`);
    const stage = part('stage'), badge = part('badge'), note = part('note'), info = part('info'), views = part('views');
    const definition = MODELS[modelId];
    const abort = new AbortController();
    const on = (target, type, handler) => target.addEventListener(type, handler, { signal: abort.signal });

    let model = null, failure = null, connected = true, lastError = null;
    let lastArrival = null, clockLag = 0, invalid = [];
    let counter, counterChangedAt = null;
    let dirty = true, visible = true, frameId = 0, lastFrame = 0, shownInfo = '';
    const playback = new Playback((v, ts) => model?.onSample(v, ts));

    // --- Sahne
    let renderer, controls, observer, resize;
    const scene = new THREE.Scene();
    const camera = new THREE.PerspectiveCamera(38, 2, 0.1, 80);

    function setView(view) {
        // Dar ekranda (telefon) aynı kadraj için kamera geri çekilir.
        const target = new THREE.Vector3(...view.target);
        const back = Math.max(1, 1.45 / camera.aspect);
        camera.position.copy(target).add(new THREE.Vector3(...view.position).sub(target).multiplyScalar(back));
        controls.target.copy(target);
        controls.update();
        dirty = true;
    }

    function button(text, click) {
        const b = document.createElement('button');
        b.type = 'button';
        b.textContent = text;
        on(b, 'click', click);
        views.append(b);
    }

    function buildScene() {
        renderer = new THREE.WebGLRenderer({ antialias: true });
        renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
        renderer.shadowMap.enabled = true;
        renderer.toneMapping = THREE.ACESFilmicToneMapping;
        renderer.domElement.setAttribute('role', 'img');
        renderer.domElement.setAttribute('aria-label', 'Makinenin canlı 3D görünümü');
        stage.prepend(renderer.domElement);

        scene.background = new THREE.Color(0x39424b);
        scene.fog = new THREE.Fog(0x39424b, 14, 32);
        const room = new THREE.PMREMGenerator(renderer);
        scene.environment = room.fromScene(new THREE.RoomEnvironment(), 0.04).texture;
        scene.environmentIntensity = 0.55;
        room.dispose();
        const sun = new THREE.DirectionalLight(0xffffff, 2.2);
        sun.position.set(1, 8, 5);
        sun.target.position.set(-2.5, 0, 0);
        sun.castShadow = true;
        sun.shadow.mapSize.set(2048, 2048);
        Object.assign(sun.shadow.camera, { left: -7, right: 7, top: 5, bottom: -5, near: 1, far: 20 });
        sun.shadow.bias = -0.0005;
        sun.shadow.normalBias = 0.02;
        const floor = new THREE.Mesh(new THREE.PlaneGeometry(60, 60), new THREE.MeshStandardMaterial({ color: 0x59626b, roughness: 0.95 }));
        floor.rotation.x = -Math.PI / 2;
        floor.receiveShadow = true;
        const grid = new THREE.GridHelper(60, 60, 0x47505a, 0x47505a);
        grid.position.y = 0.003;
        scene.add(sun, sun.target, floor, grid);

        controls = new THREE.OrbitControls(camera, renderer.domElement);
        controls.maxPolarAngle = Math.PI / 2 - 0.04;
        controls.minDistance = 0.8;
        controls.maxDistance = 25;
        // Tekerlek, modele tıklanana kadar sayfayı kaydırır.
        controls.enableZoom = false;
        on(renderer.domElement, 'pointerdown', () => controls.enableZoom = true);
        on(stage, 'pointerleave', () => controls.enableZoom = document.fullscreenElement === host);
        controls.addEventListener('change', () => dirty = true);

        resize = new ResizeObserver(() => {
            const w = stage.clientWidth, h = stage.clientHeight;
            if (!w || !h) return;
            const first = camera.userData.sized !== true;
            camera.userData.sized = true;
            renderer.setSize(w, h, false);
            camera.aspect = w / h;
            camera.updateProjectionMatrix();
            if (first) setView(definition.views[0]);
            dirty = true;
        });
        resize.observe(stage);
        observer = new IntersectionObserver(entries => { visible = entries.at(-1).isIntersecting; dirty = true; });
        observer.observe(stage);

        for (const view of definition.views) button(view.name, () => setView(view));
        if (document.fullscreenEnabled) button('Tam ekran', () => document.fullscreenElement ? document.exitFullscreen() : host.requestFullscreen());
        on(document, 'fullscreenchange', () => { controls.enableZoom = document.fullscreenElement === host; });
    }

    // --- Durum: veri canlı değilse 3D bunu açıkça gösterir
    function status(now) {
        const silence = lastArrival === null ? Infinity : now - lastArrival;
        const limit = Math.max(5000, playback.interval * 3.5);
        const time = lastArrival === null ? '' : ` Son veri: ${new Date(lastArrival).toLocaleString('tr-TR')}.`;
        if (failure) return ['bad', '3D AÇILAMADI', failure];
        if (missing.length) return ['bad', 'TAG EKSİK', `Makine şablonunda şu değerler yok: ${missing.join(', ')}.`];
        if (!model) return ['', 'YÜKLENİYOR', ''];
        if (silence > limit) return ['bad', 'VERİ YOK', `Makineden veri gelmiyor.${connected ? '' : ` ${lastError ?? 'PLC bağlantısı yok.'}`}${time}`];
        if (invalid.length) return ['bad', 'VERİ GEÇERSİZ', `Makine şu değerleri geçersiz bildiriyor: ${invalid.join(', ')}.`];
        if (counter !== undefined) {
            if (counterChangedAt === null) return ['', 'BEKLENİYOR', 'Verinin güncellendiği doğrulanıyor.'];
            if (lastArrival - counterChangedAt > Math.max(3000, playback.interval * 3))
                return ['bad', 'VERİ GÜNCELLENMİYOR', 'NCU verisi güncellenmiyor (CPU STOP olabilir).'];
        }
        if (clockLag > 15000) return ['late', `GECİKMELİ (${Math.round(clockLag / 1000)} sn)`, ''];
        return ['live', 'CANLI', ''];
    }

    function showStatus([kind, text, message]) {
        const className = `m3d-badge${kind ? ` is-${kind}` : ''}`;
        if (badge.className !== className) badge.className = className;
        if (badge.textContent !== text) badge.textContent = text;
        if (note.textContent !== message) note.textContent = message;
        note.hidden = !message;
        const stale = kind !== 'live' && kind !== 'late';
        host.classList.toggle('is-stale', stale);
        return !stale;
    }

    function showInfo(rows) {
        const key = JSON.stringify(rows);
        if (key === shownInfo) return;
        shownInfo = key;
        if (info.children.length !== rows.length)
            info.replaceChildren(...rows.map(() => {
                const cell = document.createElement('div');
                cell.append(document.createElement('dt'), document.createElement('dd'));
                return cell;
            }));
        rows.forEach(([label, value], i) => {
            info.children[i].children[0].textContent = label;
            info.children[i].children[1].textContent = value;
        });
    }

    function frame(time) {
        frameId = requestAnimationFrame(frame);
        if (time - lastFrame < FRAME_MS) return;
        lastFrame = time;
        const now = Date.now(), live = showStatus(status(now));
        const current = model && !missing.length ? playback.at(now) : null;
        if (current) {
            model.pose(current.v, current.t);
            showInfo(model.info(current.v));
        }
        if (visible && renderer && (dirty || live)) {
            renderer.render(scene, camera);
            dirty = false;
        }
    }

    async function load() {
        try {
            if (!definition) throw new Error('Bu 3D model tanımlı değil.');
            buildScene();
        } catch (error) {
            console.error(error);
            failure = 'Bu tarayıcıda 3D görüntü (WebGL) açılamadı.';
            return;
        }
        try {
            const gltf = await new THREE.GLTFLoader().loadAsync(url);
            if (abort.signal.aborted) return;
            gltf.scene.traverse(o => { if (o.isMesh) o.castShadow = o.receiveShadow = !o.material.transparent; });
            scene.add(gltf.scene);
            model = definition.create(gltf.scene);
            dirty = true;
        } catch (error) {
            console.error(error);
            failure = '3D model dosyası yüklenemedi. Sayfayı yenileyin.';
        }
    }

    load();
    frameId = requestAnimationFrame(frame);

    return {
        /** ts: cihazın okuma anı; waitedMs: paketin sunucuya varışından bu yana geçen süre; lagMs: sunucu saati - ts. */
        push(ts, waitedMs, lagMs, v) {
            const arrival = Date.now() - waitedMs;
            lastArrival = arrival;
            clockLag = lagMs;
            if (v.counter !== undefined) {
                if (counter !== undefined && v.counter !== counter) counterChangedAt = arrival;
                counter = v.counter;
            }
            invalid = [['axisValid', 'X/Y/Z eksenleri'], ['aValid', 'A ekseni'], ['tValid', 'iş bilgisi (R90-R99)']]
                .filter(([key]) => v[key] === 0).map(([, title]) => title);
            // Geçersiz okuma çizilmez; görüntü son geçerli konumda kalır.
            if (!invalid.length) playback.push(ts, arrival, v);
            dirty = true;
        },
        status(isConnected, error) { connected = isConnected; lastError = error; },
        dispose() {
            abort.abort();
            cancelAnimationFrame(frameId);
            observer?.disconnect();
            resize?.disconnect();
            controls?.dispose();
            scene.traverse(o => {
                o.geometry?.dispose();
                for (const m of [o.material].flat()) { m?.map?.dispose(); m?.dispose(); }
            });
            scene.environment?.dispose();
            renderer?.dispose();
            renderer?.forceContextLoss();
            renderer?.domElement.remove();
        }
    };
}
