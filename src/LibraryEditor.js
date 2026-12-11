(() => {
    // Keep the persisted 0.0.1 key. Jellyfin loads and saves every .chkMetadataSaver
    // inside this library editor, including inputs outside its file-format list.
    const key = '使用子目录存储媒体文件metadata';
    let nextId = 0;

    function render(section) {
        const original = section.querySelector(`input.chkMetadataSaver[data-pluginname="${key}"]`);
        const previous = section.nextElementSibling;
        if (previous?.classList.contains('metadata-organizer-option')) previous.remove();
        if (!original) return;

        const row = document.createElement('div');
        row.className = 'checkboxContainer checkboxContainer-withDescription metadata-organizer-option';
        row.innerHTML = '<label><input type="checkbox" is="emby-checkbox" class="chkMetadataSaver">' +
            '<span>将视频元数据保存到子目录</span></label>' +
            '<div class="fieldDescription checkboxFieldDescription">JPG 和 NFO 存到 metadata/，Trickplay 存到 trickplay/。</div>';
        const input = row.querySelector('input');
        const description = row.querySelector('.fieldDescription');
        description.id = 'metadata-organizer-help-' + (++nextId);
        input.setAttribute('aria-describedby', description.id);
        input.dataset.pluginname = key;
        input.dataset.defaultenabled = 'false';
        input.checked = original.checked;
        original.closest('label').remove();
        section.after(row);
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
