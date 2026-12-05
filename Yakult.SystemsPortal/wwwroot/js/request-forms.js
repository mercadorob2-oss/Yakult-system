/* Request Forms: shared behaviour for the asset forms.
   - Company / department / branch dropdowns for AD accounts that have no employee record
   - "Review before submitting" dialog (nothing is sent until the user confirms)
   - Character counters and double-submit protection */
window.RequestForms = (function () {
    'use strict';

    function byId(id) { return document.getElementById(id); }

    function setOptions(select, placeholder, items, valueKey, textKey) {
        select.innerHTML = '';
        var first = document.createElement('option');
        first.value = '';
        first.textContent = placeholder;
        select.appendChild(first);
        (items || []).forEach(function (item) {
            var o = document.createElement('option');
            o.value = item[valueKey];
            o.textContent = item[textKey];
            select.appendChild(o);
        });
    }

    function selectedText(select) {
        if (!select || !select.value || !select.selectedOptions.length) return '';
        return select.selectedOptions[0].textContent.trim();
    }

    /* ── Inline field errors ────────────────────────────────────────────── */
    function fieldOf(id) {
        var el = byId(id);
        if (!el) return null;
        return el.classList.contains('rf-field') ? el : el.closest('.rf-field');
    }

    function clearError(id) {
        var f = fieldOf(id);
        if (!f) return;
        f.classList.remove('rf-field--error');
        var msg = f.querySelector(':scope > .rf-error');
        if (msg) msg.remove();
    }

    function showError(id, message, focusId) {
        var f = fieldOf(id);
        if (!f) return;
        f.classList.add('rf-field--error');
        var msg = f.querySelector(':scope > .rf-error');
        if (!msg) {
            msg = document.createElement('span');
            msg.className = 'rf-error';
            msg.setAttribute('role', 'alert');
            f.appendChild(msg);
        }
        msg.textContent = message;
        if (!f.dataset.rfWatch) {
            f.dataset.rfWatch = '1';
            ['input', 'change'].forEach(function (evt) { f.addEventListener(evt, function () { clearError(f.id || id); }); });
        }
        f.dataset.rfFor = id;
    }

    function clearAllErrors(form) {
        form.querySelectorAll('.rf-field--error').forEach(function (f) {
            f.classList.remove('rf-field--error');
            var m = f.querySelector(':scope > .rf-error');
            if (m) m.remove();
        });
    }

    function focusFirstError(form) {
        var f = form.querySelector('.rf-field--error');
        if (!f) return;
        f.scrollIntoView({ behavior: 'smooth', block: 'center' });
        var target = f.querySelector('input:not([type=hidden]), select, textarea');
        if (target) setTimeout(function () { target.focus({ preventScroll: true }); }, 250);
    }

    /* ── Organization pickers ───────────────────────────────────────────── */
    function initOrganization(config) {
        var company = byId(config.companyId);
        var dept = byId(config.departmentId);
        var branch = byId(config.branchId);
        if (!company || !dept || !branch) return;
        var options = config.options || [];
        var initial = config.initial || {};

        function currentCompany() {
            return options.find(function (c) { return String(c.CompanyId) === String(company.value); });
        }

        function fillBranches(keepBranch) {
            var c = currentCompany();
            var list = c ? c.Branches.slice() : [];
            if (c && dept.value) {
                var valid = c.Combinations
                    .filter(function (x) { return String(x.DepartmentId) === String(dept.value) && x.BranchId != null; })
                    .map(function (x) { return String(x.BranchId); });
                list = list.filter(function (b) { return valid.indexOf(String(b.BranchId)) >= 0; });
            }
            setOptions(branch, 'Select branch', list, 'BranchId', 'BranchName');
            branch.disabled = !c;
            if (keepBranch && list.some(function (b) { return String(b.BranchId) === String(keepBranch); })) {
                branch.value = String(keepBranch);
            } else if (list.length === 1 && dept.value) {
                branch.value = String(list[0].BranchId);
            }
        }

        function fillDepartments(keepDept, keepBranch) {
            var c = currentCompany();
            setOptions(dept, 'Select department', c ? c.Departments : [], 'DepartmentId', 'DepartmentName');
            dept.disabled = !c;
            if (keepDept && c && c.Departments.some(function (d) { return String(d.DepartmentId) === String(keepDept); })) {
                dept.value = String(keepDept);
            }
            fillBranches(keepBranch);
        }

        company.addEventListener('change', function () { fillDepartments(); });
        dept.addEventListener('change', function () { fillBranches(branch.value); });

        if (initial.companyId) {
            company.value = String(initial.companyId);
            fillDepartments(initial.departmentId, initial.branchId);
        } else {
            fillDepartments();
        }
    }

    /* ── Review dialog ──────────────────────────────────────────────────── */
    function initReview(config) {
        var form = byId(config.formId);
        var overlay = byId('rfReview');
        if (!form || !overlay) return;
        var list = byId('rfReviewList');
        var errorBox = byId('rfReviewError');
        var confirmBtn = byId('rfReviewConfirm');
        var editBtn = byId('rfReviewEdit');
        var closeBtn = byId('rfReviewClose');
        var flag = byId(config.confirmFieldId);
        var trigger = byId(config.triggerId);
        var lastFocus = null;
        var submitting = false;

        function row(label, value, wide) {
            var wrap = document.createElement('div');
            if (wide) wrap.className = 'is-wide';
            var dt = document.createElement('dt');
            dt.textContent = label;
            var dd = document.createElement('dd');
            dd.textContent = value && String(value).trim() ? value : '-';
            wrap.appendChild(dt);
            wrap.appendChild(dd);
            list.appendChild(wrap);
        }

        function open() {
            list.innerHTML = '';
            (config.rows() || []).forEach(function (r) { row(r.label, r.value, r.wide); });
            errorBox.hidden = true;
            lastFocus = document.activeElement;
            overlay.hidden = false;
            document.body.style.overflow = 'hidden';
            confirmBtn.focus();
        }

        function close() {
            if (submitting) return;
            overlay.hidden = true;
            document.body.style.overflow = '';
            if (lastFocus && lastFocus.focus) lastFocus.focus();
        }

        trigger.addEventListener('click', function (e) {
            e.preventDefault();
            clearAllErrors(form);
            if (config.validate && !config.validate()) { focusFirstError(form); return; }
            open();
        });
        editBtn.addEventListener('click', close);
        closeBtn.addEventListener('click', close);
        overlay.addEventListener('click', function (e) { if (e.target === overlay) close(); });
        document.addEventListener('keydown', function (e) {
            if (e.key === 'Escape' && !overlay.hidden) close();
            if (e.key === 'Tab' && !overlay.hidden) {
                var focusable = overlay.querySelectorAll('button:not([disabled]), a[href]');
                if (!focusable.length) return;
                var first = focusable[0], last = focusable[focusable.length - 1];
                if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
                else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
            }
        });

        var reviewPanel = byId('rfReviewPanel');
        var successPanel = byId('rfSuccessPanel');
        var repeatField = config.repeatFieldId ? byId(config.repeatFieldId) : null;
        var repeatCheck = byId('rfRepeatConfirm');

        function showReviewError(message) {
            errorBox.textContent = message;
            errorBox.hidden = false;
            errorBox.scrollIntoView({ block: 'nearest' });
        }

        function showSuccess(data) {
            byId('rfSuccessNumber').textContent = data.requestNumber;
            byId('rfSuccessType').textContent = data.type;
            byId('rfSuccessStatus').textContent = data.status;
            byId('rfSuccessSummary').textContent = data.summary;
            byId('rfSuccessAt').textContent = data.submittedAt;
            var notify = byId('rfSuccessNotify');
            notify.textContent = data.notificationMessage || '';
            notify.className = 'rf-notify' + (data.notificationSent ? ' rf-notify--ok' : '');
            byId('rfTrackLink').href = data.detailsUrl;
            byId('rfAnotherLink').href = data.nextFormUrl;
            reviewPanel.hidden = true;
            successPanel.hidden = false;
            closeBtn.hidden = true;
            successPanel.scrollTop = 0;
            byId('rfTrackLink').focus();
        }

        byId('rfCopyNumber').addEventListener('click', function () {
            var number = byId('rfSuccessNumber').textContent;
            var status = byId('rfCopyStatus');
            if (navigator.clipboard && navigator.clipboard.writeText) {
                navigator.clipboard.writeText(number).then(
                    function () { status.textContent = 'Copied ' + number; },
                    function () { status.textContent = 'Select the request number to copy it.'; });
            } else {
                status.textContent = 'Select the request number to copy it.';
            }
        });

        confirmBtn.addEventListener('click', function () {
            if (submitting) return;
            errorBox.hidden = true;

            if (config.hasPrior && repeatCheck && !repeatCheck.checked) {
                showReviewError('Tick the box to confirm this is a separate request.');
                repeatCheck.focus();
                return;
            }

            submitting = true;
            flag.value = 'true';
            if (repeatField) repeatField.value = repeatCheck && repeatCheck.checked ? 'true' : 'false';
            confirmBtn.disabled = true;
            editBtn.disabled = true;
            confirmBtn.textContent = 'Submitting...';

            // Submit in the background so a problem shows inside this dialog and nothing the
            // employee typed is lost.
            fetch(form.action, {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'X-Requested-With': 'XMLHttpRequest', 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' },
                body: new URLSearchParams(new FormData(form)).toString()
            }).then(function (response) {
                return response.json().catch(function () { return {}; }).then(function (data) { return { ok: response.ok, data: data }; });
            }).then(function (result) {
                if (result.ok && result.data.requestNumber) {
                    showSuccess(result.data);
                    return;
                }
                throw new Error(result.data.error || 'Unable to submit the request right now. Please try again.');
            }).catch(function (err) {
                submitting = false;
                flag.value = 'false';
                confirmBtn.disabled = false;
                editBtn.disabled = false;
                confirmBtn.innerHTML = 'Confirm &amp; submit <span aria-hidden="true">&rarr;</span>';
                showReviewError(err.message || 'Unable to submit the request right now. Please try again.');
            });
        });
        // Pressing Enter in a single-line field should open the review, not send the form.
        form.addEventListener('submit', function (e) {
            if (flag.value !== 'true') { e.preventDefault(); trigger.click(); }
        });
    }

    /* ── Character counter ──────────────────────────────────────────────── */
    function initCounter(textareaId, counterId) {
        var area = byId(textareaId), out = byId(counterId);
        if (!area || !out) return;
        function update() { out.textContent = area.value.length.toLocaleString() + ' / ' + area.maxLength.toLocaleString(); }
        area.addEventListener('input', update);
        update();
    }

    return {
        initOrganization: initOrganization,
        initReview: initReview,
        initCounter: initCounter,
        showError: showError,
        clearError: clearError,
        selectedText: selectedText,
        byId: byId
    };
})();
