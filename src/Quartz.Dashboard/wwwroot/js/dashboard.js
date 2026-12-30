// The Quartz.NET Dashboard's browser helpers. DashboardScript imports this module into the page the first time a
// component of the circuit calls one of them, and the module defines them as the window.quartzDashboard* objects
// the components' calls name. It is not a Blazor JS initializer, and must never be named like one (*.lib.module.js):
// Blazor loads every referenced library's initializers into every Blazor app in the process, not only the dashboard
// (#4553). Importing it again, as a second circuit in the same tab does, keeps the objects already defined.

(function () {
    window.quartzDashboardClipboard = window.quartzDashboardClipboard || {
        copyText: async function (text) {
            const normalized = text ?? "";
            try {
                if (navigator.clipboard && navigator.clipboard.writeText) {
                    await navigator.clipboard.writeText(normalized);
                    return true;
                }
            }
            catch {
            }

            try {
                const textArea = document.createElement("textarea");
                textArea.value = normalized;
                textArea.setAttribute("readonly", "");
                textArea.style.position = "fixed";
                textArea.style.opacity = "0";
                textArea.style.pointerEvents = "none";
                document.body.appendChild(textArea);
                textArea.select();
                textArea.setSelectionRange(0, normalized.length);
                const copied = document.execCommand("copy");
                document.body.removeChild(textArea);
                return copied;
            }
            catch {
                return false;
            }
        }
    };

    // The dashboard's preferences, each kept in localStorage and in a cookie of the same name: qz_theme (system, light
    // or dark), qz_tz (a time zone id), qz_sidebar_collapsed, qz_history_chart and qz_history_jobs (1 or 0) and qz_scheduler (the picked
    // scheduler's key), each value URI-encoded. localStorage is the record of the choice. The cookie is its copy for the server, which
    // reads it while it prerenders the page, so the page arrives painted with the choice.
    window.quartzDashboardPrefs = window.quartzDashboardPrefs || {
        get: function (key) {
            try {
                const localStorageValue = window.localStorage.getItem(key);
                if (localStorageValue) {
                    return localStorageValue;
                }
            }
            catch {
            }

            const encodedKey = encodeURIComponent(key) + "=";
            const cookieParts = document.cookie ? document.cookie.split("; ") : [];
            for (const cookiePart of cookieParts) {
                if (!cookiePart.startsWith(encodedKey)) {
                    continue;
                }

                return decodeURIComponent(cookiePart.substring(encodedKey.length));
            }

            return null;
        },
        set: function (key, value) {
            try {
                window.localStorage.setItem(key, value);
            }
            catch {
            }

            // Path is the dashboard's base path without its trailing slash, so the cookie reaches the dashboard's root as
            // it is typed (/ops) as well as its pages and its circuit under it (/ops/_blazor); a second dashboard at
            // another path keeps its own. Earlier versions wrote it at /ops/, which a request to /ops does not carry, and
            // that copy is expired here. Kept for a year, sent on a same-site navigation, Secure on https, and not
            // HttpOnly, since this script writes it.
            const basePath = new URL(document.baseURI).pathname;
            const path = basePath.length > 1 && basePath.endsWith("/") ? basePath.slice(0, -1) : basePath;
            const encodedKey = encodeURIComponent(key);
            const encodedValue = encodeURIComponent(value);
            const secure = window.location.protocol === "https:" ? "; secure" : "";
            if (path !== basePath) {
                document.cookie = encodedKey + "=; path=" + basePath + "; max-age=0; samesite=lax" + secure;
            }

            document.cookie = encodedKey + "=" + encodedValue + "; path=" + path + "; max-age=31536000; samesite=lax" + secure;
        }
    };

    window.quartzDashboardDialog = window.quartzDashboardDialog || (function () {
        // The elements that opened the dialogs still open, newest last, each with the element focus goes to when
        // the opener cannot take it: a dialog opened from a dialog returns focus to the first one when it closes.
        const openers = [];
        const tabbable = "a[href], button:not([disabled]), input:not([disabled]):not([type='hidden']), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex='-1'])";

        const controls = function (dialog) {
            return Array.from(dialog.querySelectorAll(tabbable)).filter(function (element) {
                return element.getClientRects().length > 0;
            });
        };

        return {
            /**
             * ModalDialog's first render: remembers what focus goes back to - the opener it was handed, or else what
             * had focus, and the fallback for an opener that leaves the page - then moves focus into the dialog, to
             * the element marked data-autofocus or to the dialog itself.
             */
            open: function (dialog, returnTo, fallback) {
                openers.push({
                    opener: returnTo instanceof HTMLElement
                        ? returnTo
                        : (document.activeElement instanceof HTMLElement ? document.activeElement : null),
                    fallback: fallback instanceof HTMLElement ? fallback : null
                });
                if (!dialog) {
                    return;
                }

                const preferred = dialog.querySelector("[data-autofocus]");
                (preferred || dialog).focus();
            },

            /** Tab past the dialog's last control, onto the closing guard: back to its first. */
            focusFirst: function (dialog) {
                if (!dialog) {
                    return;
                }

                const items = controls(dialog);
                (items[0] || dialog).focus();
            },

            /** Shift+Tab before the dialog's first control, onto the opening guard: round to its last. */
            focusLast: function (dialog) {
                if (!dialog) {
                    return;
                }

                const items = controls(dialog);
                (items[items.length - 1] || dialog).focus();
            },

            /**
             * The dialog went: focus returns to what opened it, and when that cannot take it - it has left the page,
             * as a row a read took away has, or is disabled by then - to the fallback it was handed, such as the
             * page's heading. Neither scrolls the page: the reader stays where they were when the dialog opened, and
             * a heading or a listing taller than the pane would otherwise take them to its top.
             */
            close: function () {
                const entry = openers.pop();
                if (!entry) {
                    return;
                }

                if (entry.opener && entry.opener.isConnected) {
                    entry.opener.focus({ preventScroll: true });
                }

                if (document.activeElement !== entry.opener && entry.fallback && entry.fallback.isConnected) {
                    entry.fallback.focus({ preventScroll: true });
                }
            }
        };
    })();

    window.quartzDashboardKeys = window.quartzDashboardKeys || {
        /**
         * A grid that moves focus with the arrow keys in C#: the keys must not also scroll the page. Blazor cannot
         * prevent a default for some keys and not others, so the element does it for those keys alone.
         */
        holdArrowKeys: function (element) {
            if (!element || element.__qzHoldArrowKeys) {
                return;
            }

            const keys = ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End"];
            element.__qzHoldArrowKeys = function (event) {
                if (keys.indexOf(event.key) >= 0) {
                    event.preventDefault();
                }
            };

            element.addEventListener("keydown", element.__qzHoldArrowKeys);
        }
    };

    window.quartzDashboardShortcut = window.quartzDashboardShortcut || (function () {
        const listeners = new Map();
        let lastId = 0;

        return {
            /**
             * HeaderSearch's first render: Ctrl+K, or ⌘K on a Mac, goes to the search box from anywhere on the page,
             * instead of to whatever the browser does with it. A Mac's Ctrl+K stays the text field's, and an open dialog
             * keeps the focus.
             */
            add: function (input) {
                if (!input) {
                    return 0;
                }

                const mac = navigator.platform.startsWith("Mac");
                const listener = function (event) {
                    const command = mac ? event.metaKey : event.ctrlKey;
                    if (!command || event.altKey || event.shiftKey || (event.key !== "k" && event.key !== "K") || !input.isConnected
                        || document.querySelector("[aria-modal='true']")) {
                        return;
                    }

                    event.preventDefault();
                    input.focus();
                    input.select();
                };

                document.addEventListener("keydown", listener);
                listeners.set(++lastId, listener);
                return lastId;
            },

            remove: function (id) {
                const listener = listeners.get(id);
                if (listener) {
                    document.removeEventListener("keydown", listener);
                    listeners.delete(id);
                }
            }
        };
    })();

    window.quartzDashboardPlace = window.quartzDashboardPlace || (function () {
        // The rows in view when a listing was last held, each with where it stood, and the element that scrolls them.
        let held = null;

        const scrollerOf = function (element) {
            for (let node = element.parentElement; node; node = node.parentElement) {
                const overflow = getComputedStyle(node).overflowY;
                if ((overflow === "auto" || overflow === "scroll") && node.scrollHeight > node.clientHeight) {
                    return node;
                }
            }

            return document.scrollingElement;
        };

        return {
            /**
             * Notes the rows of the region that are in view, and where each stands, before the region is read again:
             * the Agenda's read after an action drops, from above the reader, the fires that passed since the last one.
             */
            hold: function (region, rowSelector) {
                held = null;
                if (!region) {
                    return;
                }

                const scroller = scrollerOf(region);
                const top = scroller === document.scrollingElement ? 0 : scroller.getBoundingClientRect().top;
                const bottom = top + scroller.clientHeight;
                const rows = [];
                for (const row of region.querySelectorAll(rowSelector)) {
                    const box = row.getBoundingClientRect();
                    if (box.bottom <= top) {
                        continue;
                    }

                    if (box.top >= bottom || rows.length === 12) {
                        break;
                    }

                    rows.push({ row: row, top: box.top });
                }

                held = rows.length > 0 ? { scroller: scroller, rows: rows } : null;
            },

            /**
             * Puts the first held row still on the page back where it stood. A browser that anchors the scroll has
             * already kept it there, and nothing moves; one that does not (Safari) would show the reader other rows.
             */
            restore: function () {
                const place = held;
                held = null;
                if (!place) {
                    return;
                }

                const kept = place.rows.find(function (entry) { return entry.row.isConnected; });
                if (!kept) {
                    return;
                }

                const moved = kept.row.getBoundingClientRect().top - kept.top;
                if (Math.abs(moved) >= 1) {
                    place.scroller.scrollTop += moved;
                }
            }
        };
    })();

    window.quartzDashboardLogFollow = window.quartzDashboardLogFollow || (function () {
        const observers = new Map();
        let lastId = 0;

        // The log's scroller is a column-reverse one: at its newest line its scrollTop is 0, and above it negative.
        const atNewest = function (element) {
            return Math.abs(element.scrollTop) < 2;
        };

        return {
            /**
             * Tells a running firing's log dialog (FireInstanceLogDialog.OnFollowingChanged) when the reader scrolls up
             * off the newest line, and when back onto it; only the changes, never every scroll. Answers the id
             * unobserve takes; 0 is never one.
             */
            observe: function (element, dotNetRef) {
                if (!element || !dotNetRef) {
                    return 0;
                }

                const id = ++lastId;
                let following = true;
                const notify = function () {
                    const now = atNewest(element);
                    if (now !== following) {
                        following = now;
                        dotNetRef.invokeMethodAsync("OnFollowingChanged", now).catch(function () { });
                    }
                };

                element.addEventListener("scroll", notify, { passive: true });
                observers.set(id, { element: element, notify: notify });
                return id;
            },

            /** Back to the newest line, which follows again. */
            toLatest: function (element) {
                if (element) {
                    element.scrollTop = 0;
                }
            },

            unobserve: function (id) {
                const observer = observers.get(id);
                if (!observer) {
                    return;
                }

                observer.element.removeEventListener("scroll", observer.notify);
                observers.delete(id);
            }
        };
    })();

    window.quartzDashboardVisibility = window.quartzDashboardVisibility || (function () {
        const observers = new Map();
        let lastId = 0;

        return {
            /**
             * Tells a polling page (AutoRefresh.OnVisibilityChanged) when its tab is hidden and when it is shown,
             * so its timer stops while nobody can see it. A tab that is hidden already is reported at once.
             * Answers the id unobserve takes; 0 is never one.
             */
            observe: function (dotNetRef) {
                if (!dotNetRef) {
                    return 0;
                }

                const id = ++lastId;
                const notify = function () {
                    dotNetRef.invokeMethodAsync("OnVisibilityChanged", document.visibilityState !== "hidden")
                        .catch(function () { });
                };

                observers.set(id, notify);
                document.addEventListener("visibilitychange", notify);
                if (document.visibilityState === "hidden") {
                    notify();
                }

                return id;
            },

            unobserve: function (id) {
                const notify = observers.get(id);
                if (!notify) {
                    return;
                }

                document.removeEventListener("visibilitychange", notify);
                observers.delete(id);
            }
        };
    })();

    window.quartzDashboardDom = window.quartzDashboardDom || {
        /**
         * The layout's frame that switched to preferences the page was not painted with has been applied with
         * qz-settling holding every transition. Laying it out now settles the new values with nothing animating, and
         * nothing changes when the class goes, so nothing animates after it either.
         */
        releaseTransitions: function (element) {
            if (!element) {
                return;
            }

            void element.offsetWidth;
            element.classList.remove("qz-settling");
        },

        /**
         * Axis pan without Blazor pointermove traffic: preview locally, commit once on pointerup.
         */
        attachTimelineAxisPan: function (axisElement, timelineRoot, dotNetRef, options) {
            if (!axisElement || !dotNetRef) {
                return;
            }

            this.detachTimelineAxisPan(axisElement);

            const state = {
                dotNetRef: dotNetRef,
                timelineRoot: timelineRoot,
                windowSpanSeconds: Number(options?.windowSpanSeconds) || 0,
                panSeconds: Number(options?.panSeconds) || 0,
                maxPanSeconds: Number(options?.maxPanSeconds) || 0,
                panning: false,
                pointerId: null,
                startX: 0,
                startPanSeconds: 0,
                widthPx: 0,
                onPointerDown: null,
                onPointerMove: null,
                onPointerUp: null
            };

            const clearPreview = function () {
                axisElement.style.transform = "";
                axisElement.classList.remove("qz-timeline-axis-track-panning");
                if (!state.timelineRoot) {
                    return;
                }

                const tracks = state.timelineRoot.querySelectorAll(".qz-timeline-trigger-track");
                for (let i = 0; i < tracks.length; i++) {
                    tracks[i].style.transform = "";
                }
            };

            const applyPreview = function (translatePx) {
                const value = translatePx ? ("translateX(" + translatePx + "px)") : "";
                axisElement.style.transform = value;
                if (!state.timelineRoot) {
                    return;
                }

                const tracks = state.timelineRoot.querySelectorAll(".qz-timeline-trigger-track");
                for (let i = 0; i < tracks.length; i++) {
                    tracks[i].style.transform = value;
                }
            };

            const clampPan = function (seconds) {
                if (!(seconds > 0)) {
                    return 0;
                }

                if (state.maxPanSeconds > 0 && seconds > state.maxPanSeconds) {
                    return state.maxPanSeconds;
                }

                return seconds;
            };

            const panFromPointer = function (clientX) {
                if (!(state.widthPx > 1) || !(state.windowSpanSeconds > 0)) {
                    return state.startPanSeconds;
                }

                const deltaFraction = (state.startX - clientX) / state.widthPx;
                return clampPan(state.startPanSeconds + (state.windowSpanSeconds * deltaFraction));
            };

            state.onPointerDown = function (event) {
                if (event.button !== undefined && event.button !== 0) {
                    return;
                }

                state.panning = true;
                state.pointerId = event.pointerId;
                state.startX = event.clientX;
                state.startPanSeconds = state.panSeconds;
                state.widthPx = axisElement.getBoundingClientRect().width;
                axisElement.classList.add("qz-timeline-axis-track-panning");
                try {
                    axisElement.setPointerCapture(event.pointerId);
                }
                catch {
                }
            };

            state.onPointerMove = function (event) {
                if (!state.panning || event.pointerId !== state.pointerId) {
                    return;
                }

                // Drag left → older (positive pan) → content shifts right.
                applyPreview(state.startX - event.clientX);
            };

            state.onPointerUp = function (event) {
                if (!state.panning || (state.pointerId !== null && event.pointerId !== state.pointerId)) {
                    return;
                }

                state.panning = false;
                const movedPx = Math.abs(event.clientX - state.startX);
                const nextPan = panFromPointer(event.clientX);
                clearPreview();
                try {
                    axisElement.releasePointerCapture(event.pointerId);
                }
                catch {
                }

                state.pointerId = null;
                if (movedPx < 3) {
                    return;
                }

                if (Math.abs(nextPan - state.startPanSeconds) < 0.5) {
                    return;
                }

                state.panSeconds = nextPan;
                state.dotNetRef.invokeMethodAsync("OnAxisPanCommitted", nextPan).catch(function () { });
            };

            axisElement.addEventListener("pointerdown", state.onPointerDown);
            axisElement.addEventListener("pointermove", state.onPointerMove);
            axisElement.addEventListener("pointerup", state.onPointerUp);
            axisElement.addEventListener("pointercancel", state.onPointerUp);
            axisElement.__qzTimelineAxisPan = state;
        },

        updateTimelineAxisPan: function (axisElement, options) {
            const state = axisElement && axisElement.__qzTimelineAxisPan;
            if (!state) {
                return;
            }

            if (state.panning) {
                return;
            }

            state.windowSpanSeconds = Number(options?.windowSpanSeconds) || 0;
            state.panSeconds = Number(options?.panSeconds) || 0;
            state.maxPanSeconds = Number(options?.maxPanSeconds) || 0;
        },

        detachTimelineAxisPan: function (axisElement) {
            const state = axisElement && axisElement.__qzTimelineAxisPan;
            if (!state) {
                return;
            }

            axisElement.removeEventListener("pointerdown", state.onPointerDown);
            axisElement.removeEventListener("pointermove", state.onPointerMove);
            axisElement.removeEventListener("pointerup", state.onPointerUp);
            axisElement.removeEventListener("pointercancel", state.onPointerUp);
            axisElement.style.transform = "";
            axisElement.classList.remove("qz-timeline-axis-track-panning");
            delete axisElement.__qzTimelineAxisPan;
        },

        /**
         * Scrolls the element with this id into view, never sideways: to the middle of the window by default, clear of
         * the toasts at its foot, as the row a save just added is; or with block "start" to the top, as a section the
         * address names by its fragment is. Nothing happens when no element has the id.
         */
        revealById: function (id, block) {
            const element = id ? document.getElementById(id) : null;
            if (element && typeof element.scrollIntoView === "function") {
                element.scrollIntoView({ block: block || "center", inline: "nearest" });
            }
        },

        /**
         * Put .qz-content back at the top after a path change. Query-only navigations keep the offset.
         */
        resetScrollTop: function (element) {
            if (!element) {
                return;
            }

            element.scrollTop = 0;
        },

        /**
         * Toggle .qz-timeline-sticky-pinned when stuck under the header (drops top radius). DOM only.
         */
        attachTimelineStickyPin: function (stickyElement) {
            if (!stickyElement) {
                return;
            }

            this.detachTimelineStickyPin(stickyElement);

            const scrollRoot = stickyElement.closest(".qz-content");
            // Where it sticks: under an application's own sticky header, not at the top (--qz-sticky-top).
            const top = parseFloat(getComputedStyle(stickyElement).top) || 0;
            // 1px more in the top rootMargin: stuck flush → not fully visible → ratio < 1.
            const observer = new IntersectionObserver(
                function (entries) {
                    const entry = entries[0];
                    if (!entry) {
                        return;
                    }

                    stickyElement.classList.toggle(
                        "qz-timeline-sticky-pinned",
                        entry.intersectionRatio < 1);
                },
                {
                    root: scrollRoot,
                    threshold: [1],
                    rootMargin: -(top + 1) + "px 0px 0px 0px"
                });

            observer.observe(stickyElement);
            stickyElement.__qzTimelineStickyPin = observer;
        },

        detachTimelineStickyPin: function (stickyElement) {
            const observer = stickyElement && stickyElement.__qzTimelineStickyPin;
            if (!observer) {
                return;
            }

            observer.disconnect();
            stickyElement.classList.remove("qz-timeline-sticky-pinned");
            delete stickyElement.__qzTimelineStickyPin;
        }
    };
})();
