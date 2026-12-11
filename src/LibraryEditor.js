(() => {
    // Keep the persisted 0.0.1 key. Jellyfin loads and saves every .chkMetadataSaver
    // inside this library editor, including inputs outside its file-format list.
    const key = '使用子目录存储媒体文件metadata';
    const boundEditors = new WeakSet();
    let nextId = 0;

    function syncPrerequisites(row) {
        const editor = row.parentElement;
        if (!editor) return;
        const input = row.querySelector('input');
        const available = editor.querySelector('#chkSaveLocal')?.checked
            && editor.querySelector('.chkSaveTrickplayLocally')?.checked;
        input.disabled = !available;
        if (input.disabled) input.checked = false;
        row.querySelector('.metadata-organizer-requirements').hidden = !!available;
    }

    function render(section) {
        const original = section.querySelector(`input.chkMetadataSaver[data-pluginname="${key}"]`);
        const previous = section.nextElementSibling;
        if (previous?.classList.contains('metadata-organizer-option')) previous.remove();
        if (!original) return;

        const row = document.createElement('div');
        row.className = 'checkboxContainer checkboxContainer-withDescription metadata-organizer-option';
        row.innerHTML = '<label><input type="checkbox" is="emby-checkbox" class="chkMetadataSaver">' +
            '<span>将视频元数据保存到子目录</span></label>' +
            '<div class="fieldDescription checkboxFieldDescription">JPG 和 NFO 存到 metadata/，Trickplay 存到 trickplay/。' +
            '<span class="metadata-organizer-requirements">请先勾选“将媒体图像保存到媒体所在文件夹”和“将进度条预览图保存在媒体旁边”。</span></div>';
        const input = row.querySelector('input');
        const description = row.querySelector('.fieldDescription');
        description.id = 'metadata-organizer-help-' + (++nextId);
        input.setAttribute('aria-describedby', description.id);
        input.dataset.pluginname = key;
        input.dataset.defaultenabled = 'false';
        input.checked = original.checked;
        original.closest('label').remove();
        section.after(row);
        const editor = row.parentElement;
        if (!boundEditors.has(editor)) {
            boundEditors.add(editor);
            editor.addEventListener('change', event => {
                if (!event.target.matches('#chkSaveLocal, .chkSaveTrickplayLocally')) return;
                const current = editor.querySelector('.metadata-organizer-option');
                if (current) syncPrerequisites(current);
            });
        }
        syncPrerequisites(row);
        // The editor assigns .checked directly after loading existing library options.
        requestAnimationFrame(() => syncPrerequisites(row));
        if (!section.querySelector('input.chkMetadataSaver')) section.classList.add('hide');
    }

    // The editor replaces the section's contents when opening a library or changing its type.
    // Only handle that replacement; checkbox decoration and other dashboard updates are unrelated.
    new MutationObserver(records => {
        const sections = new Set();
        for (const { target } of records) {
            if (target instanceof Element && target.classList.contains('metadataSavers')) sections.add(target);
        }
        for (const section of sections) render(section);
    }).observe(document.documentElement, { childList: true, subtree: true });

    document.querySelectorAll('.metadataSavers').forEach(render);
})();
