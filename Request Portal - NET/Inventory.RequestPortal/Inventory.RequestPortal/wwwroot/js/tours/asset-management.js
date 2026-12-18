/**
 * Tour: asset-management
 * Pages: AssetManagement/Index, Queue, Fulfill, History
 * Audience: IT department staff (and developers) who receive, issue and take back assets.
 *
 * One tour covers all Asset Management pages: the tour system filters out steps whose
 * element is not on the current page, so the same script works everywhere.
 * To add or reorder steps, edit the `steps` array below.
 * Element selectors map to IDs/classes in Views/AssetManagement/*.cshtml.
 */
(function () {
    'use strict';

    var TOUR_KEY = 'asset-management';

    var steps = [
        // ── 1. Welcome ──────────────────────────────────────────────────
        {
            popover: {
                title: 'Welcome to Asset Management',
                description: 'This short tour walks you through receiving units, issuing them to requesters, and taking back replaced assets. Use the buttons below to move through each step, or close the tour at any time.',
                side: 'over',
                align: 'center'
            }
        },

        // ── 2. Hamburger / sidebar ──────────────────────────────────────
        {
            element: 'button[data-bs-target="#navSidebar"]',
            popover: {
                title: 'Navigation Menu',
                description: 'Tap the menu icon to open the sidebar and jump between Asset Requests, Asset Management, and the other portal pages.',
                side: 'right',
                align: 'start'
            }
        },

        // ── 3. Notification bell ────────────────────────────────────────
        {
            element: '#notifBellBtn',
            popover: {
                title: 'Notification Bell',
                description: 'Alerts appear here when requests need you — for example when a Comptroller signs and a request arrives for receiving.',
                side: 'bottom',
                align: 'end'
            }
        },

        // ── 4. Landing cards (Index) ────────────────────────────────────
        {
            element: '.module-grid',
            popover: {
                title: 'The Four Queues',
                description: '<strong>To Receive</strong> — approved requests whose units have not arrived yet. <strong>To Issue</strong> — everything has arrived; hand it over and get the receiver signature. <strong>To Retrieve</strong> — replacements already issued; take the old asset back. <strong>History</strong> — completed requests, searchable by serial number.',
                side: 'top',
                align: 'center'
            }
        },

        // ── 5. Queue tabs (Queue) ───────────────────────────────────────
        {
            element: '.am-tabs',
            popover: {
                title: 'Queue Tabs',
                description: 'Switch between the receive, issue and retrieve queues here. The badge on each tab is its live count, and <strong>All open</strong> shows everything still waiting.',
                side: 'bottom',
                align: 'start'
            }
        },

        // ── 6. Receive form (Fulfill) ───────────────────────────────────
        {
            element: '#receiveForm',
            popover: {
                title: 'Receive Units',
                description: 'Tick each unit that arrived and enter its serial number. The item name, model/brand/specification, category and amount are prefilled from what was decided — <strong>if the decided model is unavailable, change them to what actually arrived</strong> and note it in Remarks. If IT already registered the unit in the desktop app, tick &ldquo;already registered&rdquo; instead.',
                side: 'top',
                align: 'start'
            }
        },

        // ── 7. Issue form (Fulfill) ─────────────────────────────────────
        {
            element: '#issueForm',
            popover: {
                title: 'Issue Units',
                description: 'Tick the units to hand over, choose <strong>person</strong> (the requester) or <strong>department</strong>, and capture the receiver e-signature — issuing is blocked without it. The requester gets a bell notification afterwards.',
                side: 'top',
                align: 'start'
            }
        },

        // ── 8. Return form (Fulfill, replacements only) ─────────────────
        {
            element: '.return-form',
            popover: {
                title: 'Take Back the Old Asset',
                description: 'After the replacement is issued, record the return of the old asset here: <strong>Keep</strong> (back to IT stock, holder released), <strong>Dispose</strong>, or <strong>Sell</strong> (with amount).',
                side: 'top',
                align: 'start'
            }
        },

        // ── 9. Print summary (Fulfill) ──────────────────────────────────
        {
            element: 'a[title="Print receiving / issue summary"]',
            popover: {
                title: 'Print / PDF Summary',
                description: 'Opens a printable receiving &amp; issue summary for this request — decided vs. received items, serials, issued-to details and returns — ready to save as PDF or print for the file.',
                side: 'bottom',
                align: 'end'
            }
        },

        // ── 10. Help button ─────────────────────────────────────────────
        {
            element: 'button[title="Start Guided Tour"]',
            popover: {
                title: "That's It - You're Ready!",
                description: 'You can replay this guide at any time by clicking the <strong><i class="bi bi-question-circle"></i></strong> button in the header.',
                side: 'bottom',
                align: 'end'
            }
        }
    ];

    document.addEventListener('DOMContentLoaded', function () {
        if (typeof window.YakultTour === 'undefined') return;

        window.YakultTour.register(TOUR_KEY, steps);

        // Wire the "?" help button to this tour
        window.YakultTour._setPageTourFn(function () {
            window.YakultTour.startTour(TOUR_KEY);
        });

        // Auto-launch on first visit
        window.YakultTour.autoStart(TOUR_KEY);
    });
}());
