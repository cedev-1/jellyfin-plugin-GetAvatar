(function() {
    'use strict';

    const CONFIG = {
        apiBaseUrl: '/GetAvatar',
        modalId: 'getAvatarModal'
    };

    let avatars = [];
    let selectedAvatarId = null;
    let targetUserId = null;
    let tvFocus = null;

    // TV clients (Jellyfin TV layout, LG webOS, Samsung Tizen) are driven by a remote control.
    function isTvLayout() {
        return document.documentElement.classList.contains('layout-tv') ||
            /Web0S|webOS|Tizen/i.test(navigator.userAgent);
    }

    const GRAVATAR_ERRORS = {
        400: 'Please enter a valid email address.',
        403: 'Gravatar import is not allowed.',
        404: 'No Gravatar found for this email.',
        502: 'Could not reach Gravatar. Please try again later.'
    };

    function createModal() {
        if (document.getElementById(CONFIG.modalId)) return;

        const modal = document.createElement('div');
        modal.id = CONFIG.modalId;
        modal.innerHTML = `
            <style>
                #${CONFIG.modalId} .getavatar-dialog {
                    width: 900px;
                    max-width: 90vw;
                    max-height: 90vh;
                    display: flex;
                    flex-direction: column;
                }

                #${CONFIG.modalId} .getavatar-tv-focus {
                    outline: 4px solid #fff;
                    outline-offset: 2px;
                    border-radius: 8px;
                    background: rgba(255,255,255,0.18);
                }

                #${CONFIG.modalId} .category-link.getavatar-tv-active {
                    background: rgba(255,255,255,0.35) !important;
                    font-weight: 700;
                }

                @media all and (max-width: 80em), all and (max-height: 45em) {
                    #${CONFIG.modalId} .getavatar-dialog {
                        max-width: none;
                        max-height: none;
                    }
                }
            </style>
            <div class="dialogContainer" style="display:none;">
                <div class="focuscontainer dialog dialog-fixedSize getavatar-dialog">
                    <div class="formDialogHeader">
                        <button is="paper-icon-button-light" class="btnCancel autoSize" title="Close">
                            <span class="material-icons close"></span>
                        </button>
                        <h3 class="formDialogHeaderTitle">Choose Your Avatar</h3>
                    </div>
                    <div class="formDialogContent" style="padding:2em;flex:1;display:flex;flex-direction:column;min-height:0;">
                        <p id="getAvatarTvHint" style="display:none;opacity:0.8;margin:0 0 1em 0;flex-shrink:0;">OK: choose avatar &middot; &uarr; categories, &larr; &rarr; to switch &middot; Back: close</p>
                        <div id="avatarCategoryList" style="display:none;flex-wrap:wrap;gap:0.5em;margin-bottom:1.5em;flex-shrink:0;"></div>
                        <div id="avatarGridContainer" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(100px,1fr));gap:1em;flex:1;overflow-y:auto;-webkit-overflow-scrolling:touch;min-height:0;padding-right:0.5em;"></div>
                        <div id="gravatarSection" style="display:none;align-items:center;flex-wrap:wrap;gap:1em;flex-shrink:0;padding-top:1em;border-top:1px solid rgba(255,255,255,0.1);margin-top:1em;">
                            <span style="opacity:0.8;">Gravatar</span>
                            <input type="email" id="gravatarEmailInput" class="emby-input" placeholder="you@example.com" autocomplete="email" style="flex:1;min-width:12em;" />
                            <button is="emby-button" id="gravatarBtn" class="raised button-alt" disabled>Use my Gravatar</button>
                        </div>
                        <div style="display:flex;justify-content:space-between;gap:1em;flex-shrink:0;padding-top:1.5em;border-top:1px solid rgba(255,255,255,0.1);margin-top:1em;">
                            <button is="emby-button" id="randomAvatarBtn" class="raised button-alt" style="display:flex;align-items:center;gap:0.4em;">
                                <span class="material-icons shuffle" style="margin:0;"></span>
                                <span>Random</span>
                            </button>
                            <div style="display:flex;justify-content:flex-end;gap:1em;">
                                <button is="emby-button" id="cancelAvatarBtn" class="raised button-cancel">Cancel</button>
                                <button is="emby-button" id="applyAvatarBtn" class="raised button-submit" disabled>Set as My Avatar</button>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        `;
        document.body.appendChild(modal);

        modal.querySelector('.btnCancel').onclick = closeModal;
        modal.querySelector('#cancelAvatarBtn').onclick = closeModal;
        modal.querySelector('#applyAvatarBtn').onclick = applyAvatar;
        modal.querySelector('#randomAvatarBtn').onclick = applyRandomAvatar;
        modal.querySelector('#gravatarEmailInput').oninput = updateGravatarButton;
        modal.querySelector('#gravatarBtn').onclick = applyGravatar;
        modal.querySelector('.dialogContainer').onclick = function(e) {
            if (e.target === this) closeModal();
        };

        window.addEventListener('keydown', onTvKeyDown, true);
    }

    function openModal() {
        const container = document.querySelector('#' + CONFIG.modalId + ' .dialogContainer');
        if (container) {
            container.style.display = 'flex';
            container.style.position = 'fixed';
            container.style.inset = '0';
            container.style.zIndex = '9999';
            container.style.background = 'rgba(0,0,0,0.7)';
            container.style.alignItems = 'center';
            container.style.justifyContent = 'center';
            
            // Bloquer le scroll du body sur mobile
            document.body.style.overflow = 'hidden';
            document.body.style.position = 'fixed';
            document.body.style.width = '100%';
            
            tvFocus = null;
            document.getElementById('getAvatarTvHint').style.display = isTvLayout() ? 'block' : 'none';

            loadAvatars();
            loadFeatures();
        }
    }

    function closeModal() {
        const container = document.querySelector('#' + CONFIG.modalId + ' .dialogContainer');
        if (container) {
            container.style.display = 'none';
            selectedAvatarId = null;

            // Don't keep the email address in the page once the picker is closed
            document.getElementById('gravatarEmailInput').value = '';
            updateGravatarButton();
            
            // FIX phone scroll
            document.body.style.overflow = '';
            document.body.style.position = '';
            document.body.style.width = '';
        }
    }

    async function loadAvatars() {
        const container = document.getElementById('avatarGridContainer');
        container.innerHTML = '<p style="grid-column:1/-1;text-align:center;opacity:0.7;">Loading...</p>';

        try {
            avatars = await ApiClient.fetch({
                url: ApiClient.getUrl(CONFIG.apiBaseUrl + '/Avatars'),
                type: 'GET',
                dataType: 'json'
            });

            console.log('GetAvatar: Loaded avatars', avatars);
            renderAvatars(avatars);
        } catch (error) {
            console.error('GetAvatar: Failed to load avatars', error);
            container.innerHTML = '<p style="grid-column:1/-1;text-align:center;color:#e66;">Failed to load avatars</p>';
        }
    }

    function escapeHtml(str) {
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function renderAvatars(list) {
        const container = document.getElementById('avatarGridContainer');
        const categoryList = document.getElementById('avatarCategoryList');

        if (!list || list.length === 0) {
            container.innerHTML = '<p style="grid-column:1/-1;text-align:center;opacity:0.6;">No avatars available. Contact your administrator.</p>';
            if (categoryList) {
                categoryList.style.display = 'none';
                categoryList.innerHTML = '';
            }
            return;
        }

        // Group avatars by category
        const grouped = {};
        list.forEach(function(avatar) {
            const category = avatar.Category || avatar.category || '';
            if (!grouped[category]) grouped[category] = [];
            grouped[category].push(avatar);
        });

        var categories = Object.keys(grouped).sort(function(a, b) {
            if (a === '' && b !== '') return -1;
            if (a !== '' && b === '') return 1;
            return a.localeCompare(b);
        });

        var html = '';
        var hasMultipleCategories = categories.length > 1 || categories[0] !== '';

        if (categoryList) {
            if (hasMultipleCategories) {
                var categoryHtml = '';
                categories.forEach(function(category) {
                    // On TVs only one category is shown at a time, so uncategorized avatars
                    // need their own button to be reachable again.
                    if (!category && !isTvLayout()) return;
                    var categoryId = 'avatar-category-' + (category || 'uncategorized');
                    categoryHtml += '<button class="category-link raised" data-target="' + escapeHtml(categoryId) + '" data-category="' + escapeHtml(category) + '" style="background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.15);border-radius:999px;padding:0.4em 0.9em;color:inherit;cursor:pointer;transition:all 0.2s;font-size:0.85em;white-space:nowrap;">' + escapeHtml(category || 'Other') + '</button>';
                });
                categoryList.innerHTML = categoryHtml;
                categoryList.style.display = 'flex';

                categoryList.querySelectorAll('.category-link').forEach(function(btn) {
                    btn.addEventListener('click', function() {
                        var targetId = this.getAttribute('data-target');
                        var target = document.getElementById(targetId);
                        if (target) {
                            target.scrollIntoView({ behavior: 'smooth', block: 'start' });
                        }
                    });
                });
            } else {
                categoryList.style.display = 'none';
                categoryList.innerHTML = '';
            }
        }

        categories.forEach(function(category) {
            var categoryAvatars = grouped[category];
            var categoryId = 'avatar-category-' + (category || 'uncategorized');

            if (hasMultipleCategories && category) {
                html += '<div id="' + escapeHtml(categoryId) + '" data-category-header="' + escapeHtml(category) + '" style="grid-column:1/-1;margin-top:1em;margin-bottom:0.3em;padding-bottom:0.3em;border-bottom:1px solid rgba(255,255,255,0.1);">';
                html += '<h3 style="margin:0;font-size:1em;font-weight:600;">' + escapeHtml(category) + '</h3>';
                html += '</div>';
            } else if (hasMultipleCategories) {
                html += '<div id="' + escapeHtml(categoryId) + '" style="grid-column:1/-1;"></div>';
            }

            categoryAvatars.forEach(function(avatar) {
                html += `
            <div class="avatar-option" data-id="${escapeHtml(avatar.Id)}" data-category="${escapeHtml(category)}" style="cursor:pointer;text-align:center;padding:0.5em;border:2px solid transparent;border-radius:8px;">
                <div class="getavatar-cardbox">
<<<<<<< Updated upstream
                    <img ${isTvLayout() ? 'data-src' : 'src'}="${escapeHtml(ApiClient.getUrl('/GetAvatar/Image/' + avatar.Id))}" style="width:100%;aspect-ratio:1;object-fit:cover;border-radius:4px;" />
=======
                    <img src="${escapeHtml(ApiClient.getUrl('/GetAvatar/Image/' + avatar.Id))}" loading="lazy" style="width:100%;aspect-ratio:1;object-fit:cover;border-radius:4px;" />
>>>>>>> Stashed changes
                    <div style="font-size:0.8em;margin-top:0.5em;opacity:0.8;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(avatar.Name)}</div>
                </div>
            </div>
        `;
            });
        });

        container.innerHTML = html;

        container.querySelectorAll('.avatar-option').forEach(el => {
            el.onclick = function() {
                container.querySelectorAll('.avatar-option').forEach(opt => {
                    opt.style.borderColor = 'transparent';
                    opt.style.background = '';
                });
                this.style.borderColor = '#fff';
                this.style.background = 'rgba(255,255,255,0.15)';
                selectedAvatarId = this.dataset.id;
                document.getElementById('applyAvatarBtn').disabled = false;
            };
        });

        if (isTvLayout()) {
            // On TVs show one category at a time: only its images are loaded.
            tvShowCategory(hasMultipleCategories ? categories[0] : null);
            tvSetFocus(tvFirstAvatar());
        }
    }

    // --- Remote control support (TV layout) ---------------------------------
    // The picker is a plain overlay, so Jellyfin's spatial navigation keeps moving
    // the focus on the page behind it. On TVs the arrow, OK and Back keys are handled
    // here while the picker is open.

    function tvIsOpen() {
        const container = document.querySelector('#' + CONFIG.modalId + ' .dialogContainer');
        return !!container && container.style.display !== 'none';
    }

    function tvShowCategory(category) {
        const container = document.getElementById('avatarGridContainer');
        container.querySelectorAll('[data-category-header]').forEach(function(el) {
            el.style.display = (category === null || el.dataset.categoryHeader === category) ? '' : 'none';
        });
        container.querySelectorAll('.avatar-option').forEach(function(el) {
            const visible = category === null || el.dataset.category === category;
            el.style.display = visible ? '' : 'none';
            const img = el.querySelector('img');
            if (visible && img && !img.getAttribute('src') && img.dataset.src) {
                img.setAttribute('src', img.dataset.src);
            }
        });
        document.querySelectorAll('#avatarCategoryList .category-link').forEach(function(btn) {
            btn.classList.toggle('getavatar-tv-active', btn.dataset.category === category);
        });
        container.scrollTop = 0;
    }

    function tvCandidates() {
        const dialog = document.querySelector('#' + CONFIG.modalId + ' .dialogContainer');
        const result = [];
        // The header close button is left out: Back closes the picker.
        dialog.querySelectorAll('.category-link, .avatar-option, button:not(.btnCancel)').forEach(function(el) {
            if (el.disabled) return;
            const rect = el.getBoundingClientRect();
            if (rect.width > 0 && rect.height > 0 && window.getComputedStyle(el).visibility !== 'hidden') {
                result.push(el);
            }
        });
        return result;
    }

    function tvFirstAvatar() {
        const list = tvCandidates();
        return list.find(function(el) { return el.classList.contains('avatar-option'); }) || list[0] || null;
    }

    function tvSetFocus(el) {
        if (tvFocus) tvFocus.classList.remove('getavatar-tv-focus');
        tvFocus = el;
        if (!el) return;
        el.classList.add('getavatar-tv-focus');
        if (!el.hasAttribute('tabindex')) el.setAttribute('tabindex', '0');
        el.focus({ preventScroll: true });
        el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    }

    function tvMove(direction) {
        const list = tvCandidates();
        if (!tvFocus || list.indexOf(tvFocus) < 0) {
            tvSetFocus(tvFirstAvatar());
            return;
        }
        const from = tvFocus.getBoundingClientRect();
        const fromX = from.left + from.width / 2;
        const fromY = from.top + from.height / 2;
        const horizontal = direction === 'left' || direction === 'right';
        let best = null;
        let bestDistance = Infinity;
        list.forEach(function(el) {
            if (el === tvFocus) return;
            const rect = el.getBoundingClientRect();
            const dx = rect.left + rect.width / 2 - fromX;
            const dy = rect.top + rect.height / 2 - fromY;
            const inDirection = direction === 'left' ? dx < -2 : direction === 'right' ? dx > 2 : direction === 'up' ? dy < -2 : dy > 2;
            if (!inDirection) return;
            // Left/right stay on the same row
            if (horizontal && (rect.bottom <= from.top || rect.top >= from.bottom)) return;
            const distance = horizontal ? Math.abs(dx) + 3 * Math.abs(dy) : Math.abs(dy) + 3 * Math.abs(dx);
            if (distance < bestDistance) {
                bestDistance = distance;
                best = el;
            }
        });
        if (best) tvSetFocus(best);
    }

    function tvActivate() {
        if (!tvFocus) {
            tvSetFocus(tvFirstAvatar());
            return;
        }
        if (tvFocus.classList.contains('category-link')) {
            tvShowCategory(tvFocus.dataset.category);
            tvSetFocus(tvFirstAvatar());
            return;
        }
        if (tvFocus.classList.contains('avatar-option')) {
            // One press of OK selects and applies the avatar
            tvFocus.click();
            applyAvatar();
            return;
        }
        tvFocus.click();
    }

    function onTvKeyDown(e) {
        if (!isTvLayout() || !tvIsOpen()) return;
        const typing = e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA');
        const directions = { 37: 'left', 38: 'up', 39: 'right', 40: 'down' };
        const direction = directions[e.keyCode];
        if (direction && !(typing && (e.keyCode === 37 || e.keyCode === 39))) {
            tvMove(direction);
        } else if (e.keyCode === 13 && !typing) {
            tvActivate();
        } else if (e.keyCode === 461 || e.keyCode === 10009 || e.keyCode === 27) {
            // Back: LG webOS (461), Samsung Tizen (10009), Escape
            closeModal();
        } else {
            return;
        }
        e.preventDefault();
        e.stopImmediatePropagation();
    }

    function refreshProfileImages(successMessage) {
        try { Dashboard.alert({ message: successMessage, title: 'Success' }); } catch (e) { console.warn('GetAvatar: Dashboard.alert error (success)', e); }

        try {
            const timestamp = Date.now();
            document.querySelectorAll('img').forEach(img => {
                const src = img.src || '';
                if (src.includes('/Users/') && src.includes('/Images/')) {
                    const baseUrl = src.split('?')[0];
                    img.src = baseUrl + '?t=' + timestamp;
                }
            });
            setTimeout(() => { location.reload(); }, 800);
        } catch (e) {
            console.warn('GetAvatar: image refresh error', e);
        }
    }

    async function applyAvatar() {
        if (!selectedAvatarId) return;

        const btn = document.getElementById('applyAvatarBtn');
        btn.disabled = true;
        btn.textContent = 'Applying...';

        try {
            const requestBody = { avatarId: selectedAvatarId };
            if (targetUserId) {
                requestBody.userId = targetUserId;
            }

            await ApiClient.fetch({
                url: ApiClient.getUrl(CONFIG.apiBaseUrl + '/SetAvatar'),
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify(requestBody),
                dataType: 'json'
            });

            closeModal();
            refreshProfileImages('Avatar updated!');
        } catch (error) {
            const message = (error && error.message) ? error.message : (error && error.status ? 'HTTP ' + error.status : String(error));
            console.error('GetAvatar: Failed to set avatar', message, error);
            try { Dashboard.alert({ message: 'Failed to set avatar: ' + message, title: 'Error' }); } catch (e) { alert('Failed to set avatar: ' + message); }
            btn.disabled = false;
            btn.textContent = 'Set as My Avatar';
        }
    }

    async function applyRandomAvatar() {
        if (!avatars || avatars.length === 0) {
            try { Dashboard.alert({ message: 'No avatars available.', title: 'Error' }); } catch (e) { alert('No avatars available.'); }
            return;
        }

        const btn = document.getElementById('randomAvatarBtn');
        btn.disabled = true;

        try {
            const randomIndex = Math.floor(Math.random() * avatars.length);
            const randomAvatar = avatars[randomIndex];

            const requestBody = { avatarId: randomAvatar.Id || randomAvatar.id };
            if (targetUserId) {
                requestBody.userId = targetUserId;
            }

            await ApiClient.fetch({
                url: ApiClient.getUrl(CONFIG.apiBaseUrl + '/SetAvatar'),
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify(requestBody),
                dataType: 'json'
            });

            closeModal();
            refreshProfileImages('Random avatar applied!');
        } catch (error) {
            const message = (error && error.message) ? error.message : (error && error.status ? 'HTTP ' + error.status : String(error));
            console.error('GetAvatar: Failed to apply random avatar', message, error);
            try { Dashboard.alert({ message: 'Failed to apply random avatar: ' + message, title: 'Error' }); } catch (e) { alert('Failed to apply random avatar: ' + message); }
            btn.disabled = false;
        }
    }

    async function loadFeatures() {
        const section = document.getElementById('gravatarSection');
        try {
            const features = await ApiClient.fetch({
                url: ApiClient.getUrl(CONFIG.apiBaseUrl + '/Features'),
                type: 'GET',
                dataType: 'json'
            });
            section.style.display = features && features.gravatarEnabled ? 'flex' : 'none';
        } catch (error) {
            console.warn('GetAvatar: Failed to load features', error);
            section.style.display = 'none';
        }
    }

    function updateGravatarButton() {
        const input = document.getElementById('gravatarEmailInput');
        const btn = document.getElementById('gravatarBtn');
        btn.disabled = !input.value.trim() || !input.checkValidity();
    }

    async function applyGravatar() {
        const input = document.getElementById('gravatarEmailInput');
        const btn = document.getElementById('gravatarBtn');
        const email = input.value.trim();
        if (!email) return;

        btn.disabled = true;
        btn.textContent = 'Importing...';

        try {
            const requestBody = { email: email };
            if (targetUserId) {
                requestBody.userId = targetUserId;
            }

            await ApiClient.fetch({
                url: ApiClient.getUrl(CONFIG.apiBaseUrl + '/Gravatar'),
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify(requestBody),
                dataType: 'json'
            });

            closeModal();
            refreshProfileImages('Gravatar imported!');
        } catch (error) {
            // ApiClient.fetch rejects with the Response itself on HTTP errors
            const message = GRAVATAR_ERRORS[error && error.status]
                || ((error && error.message) ? error.message : (error && error.status ? 'HTTP ' + error.status : String(error)));
            console.error('GetAvatar: Failed to import Gravatar', message, error);
            try { Dashboard.alert({ message: 'Failed to import Gravatar: ' + message, title: 'Error' }); } catch (e) { alert('Failed to import Gravatar: ' + message); }
        } finally {
            btn.textContent = 'Use my Gravatar';
            updateGravatarButton();
        }
    }

    function injectButton() {
         if (!location.hash.includes('userprofile')) return;
         if (document.getElementById('btnChooseGetAvatar')) return;

         const hashParams = new URLSearchParams(location.hash.split('?')[1]);
         targetUserId = hashParams.get('userId') || null;

         const targetSelectors = [
             '.selectImageContainer',
             '.userProfileSettingsPage .detailSection',
             '#btnDeleteImage',
             '.imageEditorContainer'
         ];

         let target = null;
         for (const selector of targetSelectors) {
             target = document.querySelector(selector);
             if (target) break;
         }

         if (!target) return;

         const btn = document.createElement('button');
         btn.id = 'btnChooseGetAvatar';
         btn.setAttribute('is', 'emby-button');
         btn.className = 'raised button-alt block';
         btn.style.marginTop = '1em';
         btn.style.display = 'flex';
         btn.style.alignItems = 'center';
         btn.style.justifyContent = 'center';
         btn.style.gap = '0.5em';
         btn.innerHTML = '<span class="material-icons person" style="margin:0;"></span><span>Choose from Gallery</span>';
         btn.onclick = function(e) {
             e.preventDefault();
             openModal();
         };

         if (target.id === 'btnDeleteImage') {
             target.parentElement.appendChild(btn);
         } else {
             target.appendChild(btn);
         }

        // console.log('GetAvatar: Button injected', targetUserId ? `for user ${targetUserId}` : 'for current user'); - DEBUG
     }

    function init() {
        console.log('GetAvatar: Initializing...');
        createModal();

        const checkPage = () => {
            setTimeout(injectButton, 300);
        };

        window.addEventListener('hashchange', checkPage);
        document.addEventListener('viewshow', checkPage);

        checkPage();
    }

    function waitForApiClient() {
        if (typeof ApiClient !== 'undefined' && typeof Dashboard !== 'undefined') {
            init();
        } else {
            setTimeout(waitForApiClient, 100);
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', waitForApiClient);
    } else {
        waitForApiClient();
    }
})();
