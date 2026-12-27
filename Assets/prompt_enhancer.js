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

/** Prompt Enhancer: button at the top-left of the prompt box, that enhances the prompt in place without generating an image.
 * (Magic Prompt's buttons sit centered on the same edge, and the token count on the right.) */
class PromptEnhancerButton {
    constructor() {
        this.label = '✨ PE Enhance';
        this.box = getRequiredElementById('alt_prompt_textbox');
        this.button = document.createElement('button');
        this.button.type = 'button';
        this.button.className = 'basic-button pe-enhance-button';
        this.button.innerText = this.label;
        this.button.title = 'Enhance the prompt.';
        this.button.addEventListener('click', () => this.enhance());
        // Prompts replaced by the button, as {before, after}, most recent last.
        this.history = [];
        this.undoButton = document.createElement('button');
        this.undoButton.type = 'button';
        this.undoButton.className = 'basic-button pe-undo-button';
        this.undoButton.innerText = '↶';
        this.undoButton.title = 'Undo enhancement (Ctrl+Z).';
        this.undoButton.addEventListener('click', () => this.undo());
        this.bar = createDiv(null, 'pe-enhance-bar');
        this.bar.appendChild(this.undoButton);
        this.bar.appendChild(this.button);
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

    /** Enables the undo button only while the prompt is still the result of an enhancement. */
    updateUndo() {
        this.undoButton.disabled = this.undoIndex() < 0;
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

    /** Sends the current generate tab parameters to be enhanced, and replaces the prompt with the result. */
    enhance() {
        if (!this.box.value.trim() || this.button.disabled) {
            return;
        }
        this.setBusy(true);
        makeWSRequest('PromptEnhancerEnhancePromptWS', this.genInput(), data => this.takeResult(data), 0, e => {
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

    /** Describes the given image with the prompt upsampler, and replaces the prompt with the result. */
    async caption(src) {
        if (this.button.disabled) {
            return;
        }
        this.setBusy(true, '✨ Captioning...');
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
            this.setBusy(false);
            showError(e);
        });
    }

    /** Handles a server message: the workflow starting (starts the timer), or the result, which goes in the prompt box unless it was interrupted, with any prompt parser warnings shown. */
    takeResult(data) {
        if (data.status == 'running') {
            this.startTimer();
            return;
        }
        this.setBusy(false);
        if (!data.interrupted) {
            let before = this.box.value;
            let savedParams = data.params ? this.setParams(data.params) : null;
            this.history.push({ before: before, after: data.prompt, savedParams: savedParams });
            this.writePrompt(data.prompt);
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
     * (getGenInput skips every parameter of a disabled group.) A parameter's own toggle, eg '[PE] Encoder Type', is still respected. */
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
        this.busyText = text;
        this.button.disabled = busy;
        this.button.innerText = busy ? text : this.label;
    }

    /** Counts the seconds since the workflow started running, ie not the time spent waiting for a backend. */
    startTimer() {
        clearInterval(this.timer);
        let start = Date.now();
        this.timer = setInterval(() => {
            this.button.innerText = `${this.busyText} ${Math.floor((Date.now() - start) / 1000)}s`;
        }, 1000);
    }
}

promptEnhancerButton = new PromptEnhancerButton();

// Shown in the Prompt Enhancer group while the backend lacks the node '[PE] Decensor' needs.
addInstallButton('promptenhancer', 'text_decensor', 'text_decensor', 'Install Text Decensor');

promptTabComplete.registerPrefix('peignore', 'Prompt Enhancer: text kept in the prompt as-is, but never shown to the prompt upsampler (eg a LoRA trigger phrase, boilerplate). Placed ahead of the enhanced text if written ahead of any other text, after it otherwise.', (prefix) => {
    return ['\nText to keep out of the prompt upsampler.'];
});

// In the 'More' dropdown, not in the visible button row. Also shown in the history panel: extensions that wrap 'buttonsForImage' (eg Base2Edit) can drop its 'isCurrentImage' argument, which would hide a current-image-only button everywhere.
registerMediaButton('PE Caption', src => promptEnhancerButton.caption(src), 'Prompt Enhancer: describe this image with the prompt upsampler, and replace the prompt with the description.\nUses the built-in \'Caption\' system prompt, unless you picked another one than \'Default\'.', ['image']);
