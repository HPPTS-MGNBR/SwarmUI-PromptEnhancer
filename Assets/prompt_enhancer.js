/** Prompt Enhancer: popup to create, edit and delete system prompts, opened from a button next to the '[PE] System Prompt' dropdown. */
class PromptEnhancerSystemPrompts {
    constructor() {
        this.prompts = {};
        this.builtins = ['Default'];
        this.selected = null;
        this.modal = null;
        postParamBuildSteps.push(() => this.addButton());
    }

    /** Adds the edit button next to the system prompt dropdown, each time the parameter list is rebuilt. */
    addButton() {
        let select = document.getElementById('input_pesystemprompt');
        if (!select || document.getElementById('pe_sysprompt_edit_button')) {
            return;
        }
        let button = document.createElement('button');
        button.id = 'pe_sysprompt_edit_button';
        button.type = 'button';
        button.className = 'basic-button pe-sysprompt-edit-button';
        button.innerText = 'Edit';
        if (!permissions.hasPermission('prompt_enhancer_edit_system_prompts')) {
            button.disabled = true;
            button.title = 'You do not have permission to edit system prompts.';
        }
        button.addEventListener('click', () => this.open());
        select.insertAdjacentElement('afterend', button);
    }

    /** Builds the popup on first use. */
    buildModal() {
        document.body.insertAdjacentHTML('beforeend', `
        <div class="modal" tabindex="-1" role="dialog" id="pe_sysprompt_modal">
            <div class="modal-dialog pe-sysprompt-dialog" role="document">
                <div class="modal-content">
                    <div class="modal-header"><h5 class="modal-title">Prompt Enhancer System Prompts</h5></div>
                    <div class="modal-body">
                        <div class="pe-sysprompt-toolbar">
                            <select class="auto-dropdown" id="pe_sysprompt_list"></select>
                            <button type="button" class="basic-button" id="pe_sysprompt_new">New</button>
                            <select class="auto-dropdown" id="pe_sysprompt_import" title="Load one of the official system prompts shipped with the extension, as a new system prompt to save."></select>
                            <input type="text" class="auto-text" id="pe_sysprompt_name" placeholder="Name" autocomplete="off">
                        </div>
                        <textarea class="auto-text auto-text-block pe-sysprompt-text" id="pe_sysprompt_text" placeholder="System prompt..."></textarea>
                    </div>
                    <div class="modal-footer">
                        <button type="button" class="btn btn-primary basic-button" id="pe_sysprompt_save">Save</button>
                        <button type="button" class="btn btn-secondary basic-button" id="pe_sysprompt_delete">Delete</button>
                        <button type="button" class="btn btn-secondary basic-button" id="pe_sysprompt_close">Close</button>
                    </div>
                </div>
            </div>
        </div>`);
        this.modal = document.getElementById('pe_sysprompt_modal');
        this.list = document.getElementById('pe_sysprompt_list');
        this.nameInput = document.getElementById('pe_sysprompt_name');
        this.textInput = document.getElementById('pe_sysprompt_text');
        this.deleteButton = document.getElementById('pe_sysprompt_delete');
        this.list.addEventListener('change', () => {
            if (!this.confirmDiscard()) {
                this.list.value = this.selected ?? '';
                return;
            }
            this.select(this.list.value);
        });
        this.importList = document.getElementById('pe_sysprompt_import');
        this.importList.addEventListener('change', () => this.importLibrary(this.importList.value));
        document.getElementById('pe_sysprompt_new').addEventListener('click', () => {
            if (this.confirmDiscard()) {
                this.select(null);
            }
        });
        // Covers the Close button, Escape and clicking outside alike.
        this.modal.addEventListener('hide.bs.modal', e => {
            if (!this.confirmDiscard()) {
                e.preventDefault();
            }
        });
        document.getElementById('pe_sysprompt_save').addEventListener('click', () => this.save());
        this.deleteButton.addEventListener('click', () => this.delete());
        document.getElementById('pe_sysprompt_close').addEventListener('click', () => $(this.modal).modal('hide'));
    }

    /** Opens the popup, on whichever system prompt is currently selected in the dropdown. */
    open() {
        if (!this.modal) {
            this.buildModal();
        }
        genericRequest('PromptEnhancerListLibrary', {}, data => {
            this.importList.innerHTML = '<option value="">Import...</option>';
            for (let name of data.names) {
                let option = document.createElement('option');
                option.value = name;
                option.textContent = name;
                this.importList.appendChild(option);
            }
        });
        genericRequest('PromptEnhancerListSystemPrompts', {}, data => {
            this.load(data);
            let current = document.getElementById('input_pesystemprompt')?.value;
            this.select(current in this.prompts ? current : this.builtins[0]);
            $(this.modal).modal('show');
        });
    }

    /** Takes in a server response listing the system prompts, and rebuilds the popup's list. */
    load(data) {
        this.prompts = data.prompts;
        this.builtins = data.builtins;
        // Placeholder shown while editing a new, not yet saved, system prompt.
        this.list.innerHTML = '<option value="" disabled hidden>(new)</option>';
        let names = Object.keys(this.prompts).sort((a, b) => a.toLowerCase().localeCompare(b.toLowerCase()));
        for (let name of names) {
            let option = document.createElement('option');
            option.value = name;
            option.textContent = name;
            this.list.appendChild(option);
        }
    }

    /** Loads an official system prompt from the extension's library into the editor, as a new unsaved system prompt. */
    importLibrary(name) {
        this.importList.value = '';
        if (!name || !this.confirmDiscard()) {
            return;
        }
        genericRequest('PromptEnhancerGetLibraryPrompt', { name: name }, data => {
            this.select(null);
            this.nameInput.value = data.name;
            this.textInput.value = data.text;
        });
    }

    /** True if the editor holds changes that were not saved. */
    isDirty() {
        if (this.selected == null) {
            return this.nameInput.value.trim() != '' || this.textInput.value.trim() != '';
        }
        return this.nameInput.value.trim() != this.selected || this.textInput.value != this.prompts[this.selected];
    }

    /** Asks before throwing away unsaved changes. True if there are none, or the user agreed to discard them. */
    confirmDiscard() {
        return !this.isDirty() || confirm('Discard your unsaved changes to this system prompt?');
    }

    /** Shows the given system prompt in the editor, or a blank one when null. */
    select(name) {
        this.selected = name;
        this.list.value = name ?? '';
        this.nameInput.value = name ?? '';
        this.textInput.value = name ? this.prompts[name] : '';
        this.deleteButton.innerText = this.builtins.includes(name) ? 'Reset' : 'Delete';
        this.deleteButton.disabled = name == null;
    }

    /** Saves the editor's content, renaming the selected system prompt if its name was changed. */
    save() {
        let name = this.nameInput.value.trim();
        if (name != this.selected && name in this.prompts && !confirm(`Overwrite the existing system prompt '${name}'?`)) {
            return;
        }
        genericRequest('PromptEnhancerSaveSystemPrompt', { name: name, text: this.textInput.value, oldName: this.selected ?? '' }, data => {
            this.load(data);
            this.select(name);
            this.syncDropdown(name);
        });
    }

    /** Deletes the selected system prompt, or resets the built-in one to its original text. */
    delete() {
        let name = this.selected;
        if (name == null || (!this.builtins.includes(name) && !confirm(`Delete the system prompt '${name}'?`))) {
            return;
        }
        genericRequest('PromptEnhancerDeleteSystemPrompt', { name: name }, data => {
            this.load(data);
            this.select(name in this.prompts ? name : this.builtins[0]);
            this.syncDropdown(this.selected);
        });
    }

    /** Refreshes the parameter dropdown's values, and selects the given system prompt in it. */
    syncDropdown(name) {
        refreshParameterValues(false, null, () => {
            let dropdown = document.getElementById('input_pesystemprompt');
            if (dropdown && name in this.prompts) {
                dropdown.value = name;
                triggerChangeFor(dropdown);
            }
        });
    }
}

promptEnhancerSystemPrompts = new PromptEnhancerSystemPrompts();

/** Prompt Enhancer: list editor for the '[PE] LoRAs' parameter, in place of its raw text box (kept hidden, as the stored value).
 * A dropdown adds a LoRA, each row has its strength and a button to remove it. */
class PromptEnhancerLoras {
    constructor() {
        postParamBuildSteps.push(() => this.build());
    }

    /** Builds the editor next to the hidden text box, each time the parameter list is rebuilt. */
    build() {
        let box = document.getElementById('input_peloras');
        if (!box || box.dataset.peLoraEditor) {
            return;
        }
        box.dataset.peLoraEditor = 'true';
        box.style.display = 'none';
        box.closest('.auto-input').classList.add('pe-lora-box');
        let editor = createDiv(null, 'pe-lora-editor');
        this.rows = createDiv(null, 'pe-lora-rows');
        this.adder = document.createElement('select');
        this.adder.className = 'auto-dropdown pe-lora-add';
        this.adder.addEventListener('focus', () => this.fillAdder());
        this.adder.addEventListener('change', () => {
            if (this.adder.value) {
                this.write([...this.read(), { name: this.adder.value, strength: 1 }]);
            }
            this.adder.value = '';
        });
        editor.appendChild(this.rows);
        editor.appendChild(this.adder);
        box.insertAdjacentElement('afterend', editor);
        this.box = box;
        // Presets, image metadata reuse and parameter resets all set the text box and trigger 'change'.
        box.addEventListener('change', () => this.render());
        let toggler = document.getElementById('input_peloras_toggle');
        if (toggler) {
            toggler.addEventListener('change', () => this.syncDisabled());
        }
        this.fillAdder();
        this.render();
    }

    /** Disables the editor controls whenever the '[PE] LoRAs' toggle is off. */
    syncDisabled() {
        let toggler = document.getElementById('input_peloras_toggle');
        let disabled = Boolean(toggler && !toggler.checked);
        if (this.adder) {
            this.adder.disabled = disabled;
        }
        if (this.rows) {
            for (let control of this.rows.querySelectorAll('input, button')) {
                control.disabled = disabled;
            }
        }
    }

    /** Parses the text box ('name:strength,name:strength') into a list of {name, strength}. */
    read() {
        let result = [];
        for (let entry of this.box.value.split(',')) {
            entry = entry.trim();
            if (!entry) {
                continue;
            }
            let colon = entry.lastIndexOf(':');
            let strength = colon < 0 ? 1 : parseFloat(entry.substring(colon + 1));
            result.push({ name: colon < 0 ? entry : entry.substring(0, colon).trim(), strength: isNaN(strength) ? 1 : strength });
        }
        return result;
    }

    /** Stores the list in the text box, and lets Swarm save it like any parameter. */
    write(loras) {
        this.box.value = loras.map(l => `${l.name}:${l.strength}`).join(',');
        triggerChangeFor(this.box);
    }

    /** Lists the available LoRAs in the add dropdown, from Swarm's own LoRA parameter. Only rebuilt when that list changed (eg after a model refresh). */
    fillAdder() {
        let names = gen_param_types.find(p => p.id == 'loras')?.values || [];
        let key = names.join('\n');
        if (this.adder.dataset.names == key && this.adder.options.length) {
            return;
        }
        this.adder.dataset.names = key;
        this.adder.innerHTML = '<option value="">Add LoRA...</option>';
        for (let name of names) {
            let option = document.createElement('option');
            option.value = name;
            option.textContent = name;
            this.adder.appendChild(option);
        }
    }

    /** Rebuilds the rows from the text box. */
    render() {
        let loras = this.read();
        this.rows.innerHTML = '';
        for (let i = 0; i < loras.length; i++) {
            let row = createDiv(null, 'pe-lora-row');
            let name = document.createElement('span');
            name.className = 'pe-lora-name';
            name.textContent = loras[i].name;
            name.title = loras[i].name;
            let strength = document.createElement('input');
            strength.type = 'number';
            strength.className = 'auto-number pe-lora-strength';
            strength.step = '0.05';
            strength.value = loras[i].strength;
            strength.title = 'Strength';
            strength.addEventListener('change', () => {
                let value = parseFloat(strength.value);
                loras[i].strength = isNaN(value) ? 1 : value;
                this.write(loras);
            });
            let remove = document.createElement('button');
            remove.type = 'button';
            remove.className = 'basic-button pe-lora-remove';
            remove.innerText = '✕';
            remove.title = 'Remove this LoRA';
            remove.addEventListener('click', () => {
                loras.splice(i, 1);
                this.write(loras);
            });
            row.appendChild(name);
            row.appendChild(strength);
            row.appendChild(remove);
            this.rows.appendChild(row);
        }
        this.syncDisabled();
    }
}

promptEnhancerLoras = new PromptEnhancerLoras();

/** Prompt Enhancer: button at the top-left of the prompt box, that enhances the prompt into the floating output panel without generating an image.
 * (Magic Prompt's buttons sit centered on the same edge, and the token count on the right.) */
class PromptEnhancerButton {
    constructor() {
        this.label = '✨ PE Enhance';
        this.box = getRequiredElementById('alt_prompt_textbox');
        this.baseBusyText = '✨ Enhancing...';
        this.standaloneLabel = 'Enhanced Prompt';
        this.timerStart = 0;
        this.button = document.createElement('button');
        this.button.type = 'button';
        this.button.className = 'basic-button pe-enhance-button';
        this.button.innerText = this.label;
        this.button.title = 'Enhance the prompt.';
        this.button.addEventListener('click', () => this.enhance());
        // Prompts replaced by 'Use', as {before, after, savedParams}, most recent last.
        this.history = [];
        this.undoButton = document.createElement('button');
        this.undoButton.type = 'button';
        this.undoButton.className = 'basic-button pe-undo-button';
        this.undoButton.innerText = '↶';
        this.undoButton.title = 'Undo enhancement (Ctrl+Z).';
        this.undoButton.addEventListener('click', () => this.undo());
        this.drawerButton = document.createElement('button');
        this.drawerButton.type = 'button';
        this.drawerButton.className = 'basic-button pe-drawer-toggle-button';
        this.drawerButton.innerText = '💬';
        this.drawerButton.title = 'Show enhanced prompt.';
        this.drawerButton.style.display = 'none';
        this.drawerButton.addEventListener('click', () => promptEnhancerLiveStream.toggleVisible());
        this.doubleEnhanceWarn = document.createElement('button');
        this.doubleEnhanceWarn.type = 'button';
        this.doubleEnhanceWarn.className = 'basic-button pe-double-enhance-warn';
        this.doubleEnhanceWarn.innerText = '⚠';
        this.doubleEnhanceWarn.style.display = 'none';
        this.doubleEnhanceWarn.addEventListener('click', () => {
            let toggle = document.getElementById('input_group_content_promptenhancer_toggle');
            if (toggle && toggle.checked) {
                toggle.click();
            }
        });
        this.bar = createDiv(null, 'pe-enhance-bar');
        this.bar.appendChild(this.undoButton);
        this.bar.appendChild(this.button);
        this.bar.appendChild(this.drawerButton);
        this.bar.appendChild(this.doubleEnhanceWarn);
        this.region = getRequiredElementById('alt_prompt_region');
        this.imageArea = getRequiredElementById('alt_prompt_image_area');
        this.region.appendChild(this.bar);
        this.box.addEventListener('input', () => this.updateUndo());
        this.box.addEventListener('change', () => this.updateUndo());
        this.updateUndo();
        // The gap above the prompt box moves with the attached images and the window size, so the buttons are placed from JS.
        // The room for them under the images comes from the CSS, inside the area Swarm already measures for its layout.
        let observer = new ResizeObserver(() => this.placeBar());
        observer.observe(this.region);
        observer.observe(this.imageArea);
        this.placeBar();
        // When the last image is removed, Swarm lays the page out before hiding the 'Clear Attachments' button, and drops its second layout call as a duplicate,
        // so the page keeps the old height until something else moves. Laying it out again once the attachments area has its final size fixes that.
        let extraArea = getRequiredElementById('alt_prompt_extra_area');
        let extraHeight = extraArea.offsetHeight;
        new ResizeObserver(() => {
            if (extraArea.offsetHeight != extraHeight) {
                extraHeight = extraArea.offsetHeight;
                genTabLayout.reapplyPositions();
            }
        }).observe(extraArea);
    }

    /** Centers the buttons vertically in the gap above the prompt box: below the region's top border, or below the attached images when there are some. Only moves the buttons, never the layout. */
    placeBar() {
        let regionTop = this.region.getBoundingClientRect().top + this.region.clientTop;
        let from = this.imageArea.children.length > 0 ? this.imageArea.getBoundingClientRect().bottom - regionTop : 0;
        let gap = this.box.getBoundingClientRect().top - regionTop - from;
        this.bar.style.top = `${from + Math.max(gap, 0) / 2}px`;
    }

    /** Index in the history of the enhancement whose result is the current prompt, or -1 if the prompt was edited since. */
    undoIndex() {
        for (let i = this.history.length - 1; i >= 0; i--) {
            if (this.history[i].after == this.box.value) {
                return i;
            }
        }
        return -1;
    }

    /** Enables the undo button only while the prompt is still the result of an enhancement, and refreshes the double-enhancement warning badge. */
    updateUndo() {
        this.undoButton.disabled = this.undoIndex() < 0;
        this.updateDoubleEnhanceWarn();
    }

    /** Shows a non-blocking warning badge when the current prompt was already applied from the floating panel while the Prompt Enhancer group is still enabled for Generate. */
    updateDoubleEnhanceWarn() {
        let toggle = document.getElementById('input_group_content_promptenhancer_toggle');
        let groupOn = Boolean(toggle && toggle.checked);
        let alreadyEnhanced = this.undoIndex() >= 0;
        if (alreadyEnhanced && groupOn) {
            this.doubleEnhanceWarn.style.display = '';
            this.doubleEnhanceWarn.title = 'Prompt was already enhanced via PE, and the Prompt Enhancer group is still enabled (Generate will enhance it again). Click to disable the Prompt Enhancer group.';
        }
        else {
            this.doubleEnhanceWarn.style.display = 'none';
        }
    }

    /** Puts back the prompt (and any music parameters changed alongside it) as they were before the enhancement that produced the current one. */
    undo() {
        let index = this.undoIndex();
        if (index < 0) {
            this.updateUndo();
            return;
        }
        let entry = this.history[index];
        this.history.length = index;
        this.writePrompt(entry.before);
        if (entry.savedParams) {
            this.restoreParams(entry.savedParams);
        }
    }

    /** Replaces the whole prompt as if typed, so the browser's own undo (Ctrl+Z) can bring the previous text back. */
    writePrompt(text) {
        let previousFocus = document.activeElement;
        this.box.focus();
        this.box.select();
        if (!document.execCommand('insertText', false, text) || this.box.value != text) {
            this.box.value = text;
        }
        if (previousFocus && previousFocus != this.box && previousFocus != document.body) {
            previousFocus.focus();
        }
        triggerChangeFor(this.box);
    }

    /** Shows or hides the small drawer toggle button next to 'PE Enhance' and reflects whether the drawer is open. */
    updateDrawerButton(hasContent, isOpen) {
        this.drawerButton.style.display = hasContent ? '' : 'none';
        this.drawerButton.classList.toggle('pe-drawer-toggle-active', hasContent && isOpen);
        this.drawerButton.title = isOpen ? 'Hide enhanced prompt.' : 'Show enhanced prompt.';
    }

    /** Replaces the prompt (and any music parameters) with text from the floating panel, keeping undo support. */
    applyExternalPrompt(text, params = null) {
        if (!text) {
            return;
        }
        let before = this.box.value;
        let savedParams = params ? this.setParams(params) : null;
        if (before != text || savedParams) {
            this.history.push({ before: before, after: text, savedParams: savedParams });
        }
        this.writePrompt(text);
    }

    /** Sends the current generate tab parameters to be enhanced, streaming into the floating output panel. */
    enhance() {
        if (!this.box.value.trim() || this.button.disabled) {
            return;
        }
        this.baseBusyText = '✨ Enhancing...';
        this.standaloneLabel = 'Enhanced Prompt';
        this.setBusy(true, this.baseBusyText);
        makeWSRequest('PromptEnhancerEnhancePromptWS', this.genInput(), data => this.takeResult(data), 0, e => {
            promptEnhancerLiveStream.abortStandalone();
            this.setBusy(false);
            showError(e);
        });
    }

    /** Fetches an image URL as a data URL, rejecting on HTTP, network, or read errors. */
    async fetchDataUrl(src) {
        let response = await fetch(src);
        if (!response.ok) {
            throw new Error(`Could not load image (${response.status} ${response.statusText}).`);
        }
        let blob = await response.blob();
        return await new Promise((resolve, reject) => {
            let reader = new FileReader();
            reader.onloadend = () => resolve(reader.result);
            reader.onerror = () => reject(new Error('Could not read image data.'));
            reader.readAsDataURL(blob);
        });
    }

    /** Describes the given image with the prompt upsampler, streaming into the floating output panel. */
    async caption(src) {
        if (this.button.disabled) {
            return;
        }
        this.baseBusyText = '✨ Captioning...';
        this.standaloneLabel = 'Caption';
        this.setBusy(true, this.baseBusyText);
        let data;
        try {
            data = src.startsWith('data:') ? src : await this.fetchDataUrl(src);
        }
        catch (e) {
            this.setBusy(false);
            showError(e.message || `${e}`);
            return;
        }
        makeWSRequest('PromptEnhancerCaptionImageWS', this.genInput({ pe_caption_image: data }), result => this.takeResult(result), 0, e => {
            promptEnhancerLiveStream.abortStandalone();
            this.setBusy(false);
            showError(e);
        });
    }

    /** Handles a server message: workflow start (timer + open panel), live stream chunks, or final result (stays in the floating panel until Use / Copy / Close). */
    takeResult(data) {
        if (data.status == 'running') {
            this.startTimer();
            let thinking = Boolean(document.getElementById('input_pethinking')?.checked);
            promptEnhancerLiveStream.startStandalone(this.standaloneLabel, thinking);
            return;
        }
        if (data.stream) {
            this.busyText = data.stream.thinking ? '💭 Thinking...' : this.baseBusyText;
            this.updateTimerText();
            promptEnhancerLiveStream.streamStandalone(data.stream.label || this.standaloneLabel, data.stream);
            return;
        }
        this.setBusy(false);
        if (data.interrupted) {
            promptEnhancerLiveStream.finishStandalone(null, null, true);
        }
        else {
            promptEnhancerLiveStream.finishStandalone(data.prompt, data.params || null, false);
        }
        if (data.parser_warnings) {
            let rect = this.button.getBoundingClientRect();
            doNoticePopover(data.parser_warnings.join('\n'), 'notice-pop-red', rect.left, rect.bottom);
        }
    }

    /** Sets generate tab parameters to the given values by ID (a music model's style, BPM, duration, ...), turning on their group and their own toggle as needed, the same way reusing an image's parameters does.
     * Returns a snapshot of the previous parameter values and toggle states so 'undo()' can restore them. */
    setParams(params) {
        let savedParams = [];
        let savedGroups = [];
        let seenGroups = new Set();
        for (let id of Object.keys(params)) {
            let param = gen_param_types.find(p => p.id == id);
            let elem = document.getElementById(`input_${id}`);
            if (!param || !elem) {
                continue;
            }
            let toggler = param.toggleable ? document.getElementById(`input_${id}_toggle`) : null;
            savedParams.push({
                param: param,
                id: id,
                value: getInputVal(elem, true),
                toggleChecked: toggler ? toggler.checked : null
            });
            let group = param.group;
            while (group) {
                if (group.toggles && !seenGroups.has(group.id)) {
                    seenGroups.add(group.id);
                    let toggle = getRequiredElementById(`input_group_content_${group.id}_toggle`);
                    savedGroups.push({ toggle: toggle, checked: toggle.checked });
                    if (!toggle.checked) {
                        toggle.click();
                    }
                }
                group = group.parent;
            }
            if (toggler && !toggler.checked) {
                toggler.checked = true;
                doToggleEnable(elem.id);
            }
            setDirectParamValue(param, params[id]);
        }
        return { params: savedParams, groups: savedGroups };
    }

    /** Restores parameters and group toggles captured by 'setParams'. */
    restoreParams(saved) {
        for (let item of saved.params) {
            let elem = document.getElementById(`input_${item.id}`);
            if (!elem) {
                continue;
            }
            if (item.value != null) {
                setDirectParamValue(item.param, item.value);
            }
            if (item.toggleChecked != null) {
                let toggler = document.getElementById(`input_${item.id}_toggle`);
                if (toggler && toggler.checked != item.toggleChecked) {
                    toggler.checked = item.toggleChecked;
                    doToggleEnable(elem.id);
                }
            }
        }
        for (let g of saved.groups) {
            if (g.toggle && g.toggle.checked != g.checked) {
                g.toggle.click();
            }
        }
    }

    /** The generate tab's input, plus the Prompt Enhancer parameters even while their group is toggled off: the buttons are an explicit request, so they use the settings as shown.
     * (getGenInput skips every parameter of a disabled group.) A parameter's own toggle, eg '[PE] Max Length', is still respected. */
    genInput(overrides = {}) {
        let input = getGenInput(overrides);
        for (let param of gen_param_types) {
            let group = param.original_group || param.group;
            if (group?.id != 'promptenhancer' || param.id in input || param.feature_missing) {
                continue;
            }
            if (param.toggleable && !getRequiredElementById(`input_${param.id}_toggle`).checked) {
                continue;
            }
            let val = getInputVal(getRequiredElementById(`input_${param.id}`), true);
            if (val != null) {
                input[param.id] = val;
            }
        }
        return input;
    }

    /** Locks the button while a request is running. */
    setBusy(busy, text = '✨ Enhancing...') {
        clearInterval(this.timer);
        this.timer = null;
        this.timerStart = 0;
        this.busyText = text;
        this.button.disabled = busy;
        this.button.innerText = busy ? text : this.label;
    }

    /** Updates the button label with the current busy text and elapsed seconds, if the timer is active. */
    updateTimerText() {
        if (!this.button.disabled) {
            return;
        }
        if (this.timerStart > 0) {
            this.button.innerText = `${this.busyText} ${Math.floor((Date.now() - this.timerStart) / 1000)}s`;
        }
        else {
            this.button.innerText = this.busyText;
        }
    }

    /** Counts the seconds since the workflow started running, ie not the time spent waiting for a backend. */
    startTimer() {
        clearInterval(this.timer);
        this.timerStart = Date.now();
        this.updateTimerText();
        this.timer = setInterval(() => this.updateTimerText(), 1000);
    }
}

promptEnhancerButton = new PromptEnhancerButton();

/** Prompt Enhancer: live-stream floating panel anchored above the prompt box, shared by 'PE Enhance', 'PE Caption' and normal 'Generate' runs.
 * Keeps the user's original prompt untouched until they click 'Use'. Closes into a small toggle button next to 'PE Enhance' on 'Use'/'Copy'/'✕' (and automatically when a 'Generate' image finishes). */
class PromptEnhancerLiveStream {
    constructor() {
        this.socket = null;
        this.idleCloseTimer = null;
        this.mode = null;
        this.activeKey = null;
        this.activeRequestId = null;
        this.activeLabel = 'Enhanced Prompt';
        this.isThinking = false;
        this.running = false;
        this.currentText = '';
        this.pendingParams = null;
        this.hasContent = false;
        this.visible = false;
        this.timer = null;
        this.startedAt = 0;
        this.copyHideTimer = null;
        this.buildDrawer();
        postParamBuildSteps.push(() => this.bindToggle());
        if (typeof mainGenHandler != 'undefined' && mainGenHandler.doGenerate) {
            let origDoGenerate = mainGenHandler.doGenerate.bind(mainGenHandler);
            mainGenHandler.doGenerate = (...args) => {
                if (!args[0]?._preview) {
                    this.onGenerateStart();
                }
                return origDoGenerate(...args);
            };
        }
        let interruptButton = document.getElementById('alt_interrupt_button');
        if (interruptButton) {
            interruptButton.addEventListener('click', () => this.markInterrupted());
        }
        window.addEventListener('beforeunload', () => this.disconnect());
    }

    /** Creates the floating drawer inside '#alt_prompt_region' (positioned above it so Swarm's layout height never shifts). */
    buildDrawer() {
        let region = getRequiredElementById('alt_prompt_region');
        let drawer = createDiv('pe_stream_drawer', 'pe-stream-drawer');
        drawer.style.display = 'none';
        let header = createDiv(null, 'pe-stream-header');
        this.statusElem = document.createElement('span');
        this.statusElem.className = 'pe-stream-status';
        let actions = createDiv(null, 'pe-stream-actions');
        this.useButton = document.createElement('button');
        this.useButton.type = 'button';
        this.useButton.className = 'basic-button pe-stream-btn';
        this.useButton.innerText = 'Use';
        this.useButton.title = 'Replace the prompt box with this enhanced prompt (Undo restores the original) and close.';
        this.useButton.disabled = true;
        this.useButton.addEventListener('click', () => {
            promptEnhancerButton.applyExternalPrompt(this.currentText, this.pendingParams);
            this.hide();
        });
        this.copyButton = document.createElement('button');
        this.copyButton.type = 'button';
        this.copyButton.className = 'basic-button pe-stream-btn';
        this.copyButton.innerText = 'Copy';
        this.copyButton.title = 'Copy streamed text to clipboard and close.';
        this.copyButton.disabled = true;
        this.copyButton.addEventListener('click', () => this.copyText());
        let closeButton = document.createElement('button');
        closeButton.type = 'button';
        closeButton.className = 'basic-button pe-stream-btn';
        closeButton.innerText = '✕';
        closeButton.title = 'Hide live stream panel.';
        closeButton.addEventListener('click', () => this.hide());
        actions.appendChild(this.useButton);
        actions.appendChild(this.copyButton);
        actions.appendChild(closeButton);
        header.appendChild(this.statusElem);
        header.appendChild(actions);
        this.bodyElem = createDiv(null, 'pe-stream-body');
        drawer.appendChild(header);
        drawer.appendChild(this.bodyElem);
        region.appendChild(drawer);
        this.drawer = drawer;
    }

    /** Opens the drawer for a standalone 'PE Enhance' or 'PE Caption' run. */
    startStandalone(label, thinking) {
        this.mode = 'standalone';
        this.activeKey = 'standalone';
        this.activeRequestId = null;
        this.activeLabel = label || 'Enhanced Prompt';
        this.isThinking = Boolean(thinking);
        this.running = true;
        this.currentText = '';
        this.pendingParams = null;
        this.hasContent = true;
        this.bodyElem.textContent = '';
        this.bodyElem.classList.toggle('pe-stream-thinking', this.isThinking);
        this.useButton.disabled = true;
        this.copyButton.disabled = true;
        this.show();
        this.startTimer();
    }

    /** Applies a live thinking or response chunk during a standalone 'PE Enhance' or 'PE Caption' run. */
    streamStandalone(label, stream) {
        if (this.mode != 'standalone' || !this.running) {
            this.startStandalone(label, stream.thinking);
        }
        else if (label) {
            this.activeLabel = label;
        }
        this.applyChunk(Boolean(stream.thinking), stream.text ?? '');
    }

    /** Completes a standalone 'PE Enhance' or 'PE Caption' run. Keeps the panel open until the user clicks Use, Copy, or Close. */
    finishStandalone(text, params, interrupted) {
        this.stopTimer();
        this.running = false;
        this.isThinking = false;
        this.bodyElem.classList.remove('pe-stream-thinking');
        if (interrupted) {
            let hasText = this.currentText.trim() != '';
            this.useButton.disabled = !hasText;
            this.copyButton.disabled = !hasText;
            if (!hasText) {
                this.hasContent = false;
                this.hide();
                return;
            }
            let elapsed = this.startedAt > 0 ? ` (${Math.floor((Date.now() - this.startedAt) / 1000)}s)` : '';
            this.startedAt = 0;
            this.statusElem.textContent = `✨ ${this.activeLabel} — interrupted${elapsed}`;
            return;
        }
        this.mode = 'standalone';
        this.activeKey = 'standalone';
        this.activeRequestId = null;
        this.activeLabel = promptEnhancerButton.standaloneLabel || 'Enhanced Prompt';
        this.hasContent = true;
        this.currentText = text ?? '';
        this.pendingParams = params || null;
        this.bodyElem.textContent = this.currentText;
        this.bodyElem.scrollTop = this.bodyElem.scrollHeight;
        let hasText = this.currentText.trim() != '';
        this.useButton.disabled = !hasText;
        this.copyButton.disabled = !hasText;
        let elapsed = this.startedAt > 0 ? ` (${Math.floor((Date.now() - this.startedAt) / 1000)}s)` : '';
        this.startedAt = 0;
        this.statusElem.textContent = `✨ ${this.activeLabel}${elapsed}`;
        this.show();
    }

    /** Cleans up an in-flight standalone stream when the request errors out. */
    abortStandalone() {
        if (this.mode != 'standalone' || !this.running) {
            return;
        }
        this.finishStandalone(null, null, true);
    }

    /** Updates the drawer body and controls for a streamed thinking or response snapshot. */
    applyChunk(isThinking, text) {
        this.isThinking = isThinking;
        this.bodyElem.classList.toggle('pe-stream-thinking', isThinking);
        let stickToBottom = this.bodyElem.scrollHeight - this.bodyElem.scrollTop - this.bodyElem.clientHeight < 24;
        this.currentText = text;
        this.bodyElem.textContent = text;
        if (stickToBottom) {
            this.bodyElem.scrollTop = this.bodyElem.scrollHeight;
        }
        let hasResponse = !isThinking && text.trim() != '';
        this.useButton.disabled = !hasResponse;
        this.copyButton.disabled = text.trim() == '';
        this.updateStatus();
    }

    /** True if Prompt Enhancer is enabled via its parameter group toggle or referenced by any active preset. */
    shouldListen() {
        if (!currentBackendFeatureSet.includes('text_generate')) {
            return false;
        }
        let toggle = document.getElementById('input_group_content_promptenhancer_toggle');
        if (toggle && toggle.checked) {
            return true;
        }
        if (typeof currentPresets != 'undefined' && Array.isArray(currentPresets)) {
            for (let preset of currentPresets) {
                if (!preset?.param_map) {
                    continue;
                }
                for (let key of Object.keys(preset.param_map)) {
                    if (key == 'pepromptupsampler' || key == 'pesystemprompt') {
                        return true;
                    }
                }
            }
        }
        let promptBox = document.getElementById('alt_prompt_textbox');
        if (promptBox && promptBox.value.toLowerCase().includes('<preset:')) {
            return true;
        }
        return false;
    }

    /** Binds the Prompt Enhancer group toggle whenever parameters are rebuilt, disconnecting immediately if turned off and updating the warning badge. */
    bindToggle() {
        let toggle = document.getElementById('input_group_content_promptenhancer_toggle');
        if (toggle && !toggle.dataset.peStreamBound) {
            toggle.dataset.peStreamBound = 'true';
            toggle.addEventListener('change', () => {
                if (!this.shouldListen()) {
                    this.disconnect();
                }
                promptEnhancerButton.updateDoubleEnhanceWarn();
            });
        }
        promptEnhancerButton.updateDoubleEnhanceWarn();
    }

    /** Opens the stream websocket on demand when a generation starts, and schedules an idle disconnect so no socket lingers after generation ends. */
    onGenerateStart() {
        if (!this.shouldListen()) {
            return;
        }
        clearTimeout(this.idleCloseTimer);
        this.idleCloseTimer = null;
        this.connect();
        this.scheduleIdleClose(15000);
    }

    /** Closes the stream websocket once idle (no active stream and no waiting generations), avoiding lingering idle sockets across server shutdowns. */
    scheduleIdleClose(delayMs) {
        clearTimeout(this.idleCloseTimer);
        this.idleCloseTimer = setTimeout(() => {
            this.idleCloseTimer = null;
            let waiting = typeof num_waiting_gens != 'undefined' ? num_waiting_gens : 0;
            if (this.running || waiting > 0) {
                this.scheduleIdleClose(5000);
                return;
            }
            this.disconnect();
        }, delayMs);
    }

    /** Opens the session-scoped live-stream websocket if not already open or connecting. */
    connect() {
        if (session_id == null) {
            return;
        }
        if (this.socket && (this.socket.readyState == WebSocket.OPEN || this.socket.readyState == WebSocket.CONNECTING)) {
            return;
        }
        let ws = makeWSRequest('PromptEnhancerStreamWS', {}, data => {
            if (data.pe_stream) {
                this.handleEvent(data.pe_stream);
            }
        }, 0, () => {
            // Silent error handler: stream socket is best-effort and reopened on next Generate.
        });
        if (!ws) {
            return;
        }
        this.socket = ws;
        ws.addEventListener('close', () => {
            if (this.socket == ws) {
                this.socket = null;
            }
        });
    }

    /** Closes the live-stream websocket cleanly and cancels any pending idle close timer. */
    disconnect() {
        clearTimeout(this.idleCloseTimer);
        this.idleCloseTimer = null;
        if (this.socket) {
            let ws = this.socket;
            this.socket = null;
            try {
                if (ws.readyState == WebSocket.OPEN || ws.readyState == WebSocket.CONNECTING) {
                    ws.close();
                }
            }
            catch (e) {
            }
        }
    }

    /** Handles a 'start', 'chunk', 'done', or 'gen_done' message from PromptEnhancerStreamWS. */
    handleEvent(msg) {
        if (msg.event == 'gen_done') {
            if (this.mode == 'generate' && this.activeRequestId == msg.request_id && !this.running) {
                this.hide();
            }
            this.scheduleIdleClose(5000);
            return;
        }
        let key = `${msg.request_id}:${msg.node_id}`;
        if (msg.event == 'start') {
            clearTimeout(this.idleCloseTimer);
            this.idleCloseTimer = null;
            this.mode = 'generate';
            this.activeKey = key;
            this.activeRequestId = msg.request_id;
            this.activeLabel = msg.label || 'Enhanced Prompt';
            this.isThinking = Boolean(msg.thinking);
            this.running = true;
            this.currentText = '';
            this.pendingParams = null;
            this.hasContent = true;
            this.bodyElem.textContent = '';
            this.bodyElem.classList.toggle('pe-stream-thinking', this.isThinking);
            this.useButton.disabled = true;
            this.copyButton.disabled = true;
            this.show();
            this.startTimer();
            return;
        }
        if (msg.event == 'chunk') {
            if (this.activeKey != key) {
                clearTimeout(this.idleCloseTimer);
                this.idleCloseTimer = null;
                this.mode = 'generate';
                this.activeKey = key;
                this.activeRequestId = msg.request_id;
                this.activeLabel = msg.label || 'Enhanced Prompt';
                this.running = true;
                this.pendingParams = null;
                this.hasContent = true;
                this.show();
                this.startTimer();
            }
            this.applyChunk(Boolean(msg.thinking), msg.text ?? '');
            return;
        }
        if (msg.event == 'done') {
            if (this.activeKey != key) {
                return;
            }
            this.stopTimer();
            this.running = false;
            this.isThinking = false;
            this.bodyElem.classList.remove('pe-stream-thinking');
            if (typeof msg.text == 'string') {
                this.currentText = msg.text;
                this.bodyElem.textContent = msg.text;
            }
            let hasText = this.currentText.trim() != '';
            this.useButton.disabled = !hasText;
            this.copyButton.disabled = !hasText;
            let elapsed = this.startedAt > 0 ? ` (${Math.floor((Date.now() - this.startedAt) / 1000)}s)` : '';
            this.startedAt = 0;
            this.statusElem.textContent = msg.aborted ? `✨ ${this.activeLabel} — stopped${elapsed}` : `✨ ${this.activeLabel}${elapsed}`;
            if (msg.aborted) {
                this.scheduleIdleClose(5000);
            }
        }
    }

    /** Marks any in-flight stream as interrupted when the user clicks Interrupt. */
    markInterrupted() {
        this.scheduleIdleClose(5000);
        if (!this.running || this.mode != 'generate') {
            return;
        }
        this.stopTimer();
        this.running = false;
        this.isThinking = false;
        this.bodyElem.classList.remove('pe-stream-thinking');
        let hasText = this.currentText.trim() != '';
        this.useButton.disabled = !hasText;
        this.copyButton.disabled = !hasText;
        let elapsed = this.startedAt > 0 ? ` (${Math.floor((Date.now() - this.startedAt) / 1000)}s)` : '';
        this.startedAt = 0;
        this.statusElem.textContent = `✨ ${this.activeLabel} — interrupted${elapsed}`;
    }

    /** Starts the live elapsed timer in the drawer header. */
    startTimer() {
        this.stopTimer();
        this.startedAt = Date.now();
        this.updateStatus();
        this.timer = setInterval(() => this.updateStatus(), 1000);
    }

    /** Stops the live elapsed timer. */
    stopTimer() {
        clearInterval(this.timer);
        this.timer = null;
    }

    /** Refreshes the drawer header while streaming is in progress. */
    updateStatus() {
        if (!this.running) {
            return;
        }
        let sec = Math.floor((Date.now() - this.startedAt) / 1000);
        let prefix = this.isThinking ? '💭 Thinking' : (this.activeLabel == 'Caption' ? '✨ Captioning' : '✨ Enhancing');
        let suffix = this.activeLabel != 'Enhanced Prompt' && this.activeLabel != 'Caption' ? ` (${this.activeLabel})` : '';
        this.statusElem.textContent = `${prefix}${suffix}... ${sec}s`;
    }

    /** Shows the drawer and updates the toggle button next to 'PE Enhance'. */
    show() {
        clearTimeout(this.copyHideTimer);
        this.copyHideTimer = null;
        this.copyButton.innerText = 'Copy';
        this.visible = true;
        this.drawer.style.display = '';
        promptEnhancerButton.updateDrawerButton(this.hasContent, true);
    }

    /** Hides the drawer into the small toggle button next to 'PE Enhance'. */
    hide() {
        clearTimeout(this.copyHideTimer);
        this.copyHideTimer = null;
        this.copyButton.innerText = 'Copy';
        this.visible = false;
        this.drawer.style.display = 'none';
        promptEnhancerButton.updateDrawerButton(this.hasContent, false);
    }

    /** Toggles the floating drawer open or closed from the small button next to 'PE Enhance'. */
    toggleVisible() {
        if (!this.hasContent) {
            return;
        }
        if (this.visible) {
            this.hide();
        }
        else {
            this.show();
        }
    }

    /** Copies the currently displayed text to the clipboard, briefly flashes 'Copied', then closes into the toggle button. */
    copyText() {
        if (!this.currentText) {
            return;
        }
        let done = () => {
            clearTimeout(this.copyHideTimer);
            this.copyButton.innerText = 'Copied';
            this.copyHideTimer = setTimeout(() => this.hide(), 250);
        };
        if (navigator.clipboard && navigator.clipboard.writeText) {
            navigator.clipboard.writeText(this.currentText).then(done).catch(() => {});
        }
        else {
            let tmp = document.createElement('textarea');
            tmp.value = this.currentText;
            document.body.appendChild(tmp);
            tmp.select();
            document.execCommand('copy');
            tmp.remove();
            done();
        }
    }
}

promptEnhancerLiveStream = new PromptEnhancerLiveStream();

// Shown in the Prompt Enhancer group while the backend lacks the node '[PE] Decensor' needs.
addInstallButton('promptenhancer', 'text_decensor', 'text_decensor', 'Install Text Decensor');

promptTabComplete.registerPrefix('peignore', 'Prompt Enhancer: text kept in the prompt as-is, but never shown to the prompt upsampler (eg a LoRA trigger phrase, boilerplate). Placed ahead of the enhanced text if written ahead of any other text, after it otherwise.', (prefix) => {
    return ['\nText to keep out of the prompt upsampler.'];
});

// In the 'More' dropdown, not in the visible button row. Also shown in the history panel: extensions that wrap 'buttonsForImage' (eg Base2Edit) can drop its 'isCurrentImage' argument, which would hide a current-image-only button everywhere.
registerMediaButton('PE Caption', src => promptEnhancerButton.caption(src), 'Prompt Enhancer: describe this image with the prompt upsampler, and replace the prompt with the description.\nUses the built-in \'Caption\' system prompt, unless you picked another one than \'Default\'.', ['image']);
