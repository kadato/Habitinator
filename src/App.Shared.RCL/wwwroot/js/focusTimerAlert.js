// Browser chime + system notification for focus "time's up", used from Blazor IJSRuntime.
// eslint-disable-next-line no-unused-vars
globalThis.habitinatorFocusTimeUp = function (title, body, playSound, showSystemNotification) {
    if (playSound) {
        playChime();
    }

    if (showSystemNotification) {
        triggerSystemNotification(title, body, "habitinator-focus");
    }
};

// Browser chime + system notification for break completed, used from Blazor IJSRuntime.
// eslint-disable-next-line no-unused-vars
globalThis.habitinatorBreakTimeUp = function (title, body, playSound, showSystemNotification) {
    if (playSound) {
        playBreakChime();
    }

    if (showSystemNotification) {
        triggerSystemNotification(title, body, "habitinator-break");
    }
};

function playChime() {
    playTones([880, 880, 880], { spacing: 0.22, peak: 0.18, peakAt: 0.01, decayAt: 0.14, stopAt: 0.15 }, [120, 80, 120]);
}

function playBreakChime() {
    // A gentle two-tone chime, C5 then E5.
    playTones([523.25, 659.25], { spacing: 0.3, peak: 0.15, peakAt: 0.02, decayAt: 0.25, stopAt: 0.28 }, [150, 100, 150]);
}

function playTones(tones, timings, vibrationPattern) {
    try {
        const Ctx = globalThis.AudioContext || globalThis.webkitAudioContext;
        if (Ctx) {
            if (!globalThis._habitinatorAudioCtx) {
                globalThis._habitinatorAudioCtx = new Ctx();
            }
            const ctx = globalThis._habitinatorAudioCtx;
            if (ctx.state === "suspended") {
                ctx.resume();
            }
            const t0 = ctx.currentTime;
            for (let i = 0; i < tones.length; i++) {
                const o = ctx.createOscillator();
                const g = ctx.createGain();
                o.type = "sine";
                o.frequency.value = tones[i];
                o.connect(g);
                g.connect(ctx.destination);
                const start = t0 + i * timings.spacing;
                g.gain.setValueAtTime(0.0001, start);
                g.gain.exponentialRampToValueAtTime(timings.peak, start + timings.peakAt);
                g.gain.exponentialRampToValueAtTime(0.0001, start + timings.decayAt);
                o.start(start);
                o.stop(start + timings.stopAt);
            }
        }
    } catch (e) {
        console.warn("Audio Context playback failed:", e);
    }

    try {
        if (typeof navigator.vibrate === "function") {
            navigator.vibrate(vibrationPattern);
        }
    } catch (e) {
        console.warn("Vibration failed:", e);
    }
}

function triggerSystemNotification(title, body, tag = "habitinator-focus") {
    if (typeof Notification === "undefined") {
        return;
    }
    if (Notification.permission === "granted") {
        try {
            new Notification(title, { body, tag, renotify: true });
        } catch (e) {
            console.warn("Notification creation failed:", e);
        }
    } else if (Notification.permission === "default") {
        Notification.requestPermission().then(function (perm) {
            if (perm === "granted") {
                try {
                    new Notification(title, { body, tag });
                } catch (e) {
                    console.warn("Notification creation failed:", e);
                }
            }
        }).catch(function (error) {
            console.warn("Notification permission request failed:", error);
        });
    }
}

// Requests notification permission from a user gesture. Browsers reject
// permission prompts raised from timer callbacks, so the settings page calls this.
globalThis.habitinatorRequestNotificationPermission = function () {
    if (typeof Notification === "undefined") {
        return Promise.resolve(false);
    }
    if (Notification.permission === "granted") {
        return Promise.resolve(true);
    }
    if (Notification.permission === "denied") {
        return Promise.resolve(false);
    }
    return Notification.requestPermission().then(function (permission) {
        return permission === "granted";
    }).catch(function () {
        return false;
    });
};
