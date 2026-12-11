// Run against the disposable jellyfin-test instance with Playwright installed.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');

async function verify() {
    const base = 'http://127.0.0.1:18096';
    const key = '使用子目录存储媒体文件metadata';
    const credentials = JSON.parse(fs.readFileSync(path.join(__dirname, '../jellyfin-test/test-login.json')));
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH });
    try {
        const page = await browser.newPage();
        const login = await page.request.post(base + '/Users/AuthenticateByName', {
            data: credentials,
            headers: { Authorization: 'MediaBrowser Client="Organizer test", Device="Verifier", DeviceId="prerequisites", Version="1"' }
        });
        assert.ok(login.ok());
        const user = await login.json();
        const headers = { Authorization: `MediaBrowser Client="Organizer test", Device="Verifier", DeviceId="prerequisites", Version="1", Token="${user.AccessToken}"` };
        async function control() {
            const response = await page.request.get(base + '/Library/VirtualFolders', { headers });
            assert.equal(response.status(), 200);
            const library = (await response.json()).find(lib => lib.Name === 'Control');
            assert.deepEqual(library.Locations, ['/media/Control']);
            return library;
        }
        const library = await control();
        async function save(options) {
            const response = await page.request.post(base + '/Library/VirtualFolders/LibraryOptions', {
                headers, data: { Id: library.ItemId, LibraryOptions: options }
            });
            assert.equal(response.status(), 204);
        }

        try {
            for (const images of [false, true]) {
                for (const trickplay of [false, true]) {
                    await save({ ...library.LibraryOptions, SaveLocalMetadata: images, SaveTrickplayWithMedia: trickplay, MetadataSavers: ['Nfo', key] });
                    const saved = (await control()).LibraryOptions;
                    assert.deepEqual(saved.MetadataSavers, images && trickplay ? ['Nfo', key] : ['Nfo']);
                    assert.equal(saved.SaveLocalMetadata, images);
                    assert.equal(saved.SaveTrickplayWithMedia, trickplay);
                }
            }
            await page.addInitScript(({ base, user }) => {
                localStorage.setItem('jellyfin_credentials', JSON.stringify({ Servers: [{
                    Id: user.ServerId, ManualAddress: base, LastConnectionMode: 2,
                    AccessToken: user.AccessToken, UserId: user.User.Id, DateLastAccessed: Date.now()
                }] }));
            }, { base, user });
            await page.goto(base + '/web/#/dashboard/libraries');
            const card = page.locator('.MuiCard-root').filter({ has: page.getByText('Control', { exact: true }) });
            await card.locator('button').last().click();
            await page.getByText('Manage library', { exact: true }).click();
            const option = page.getByRole('checkbox', { name: '将视频元数据保存到子目录' });
            const row = page.locator('.metadata-organizer-option');
            await option.waitFor({ state: 'attached' });
            await page.waitForFunction(() => document.querySelector('.metadata-organizer-option input')?.checked === true);
            for (const selector of ['#chkSaveLocal', '.chkSaveTrickplayLocally']) {
                const native = page.locator(selector).locator('..');
                await native.click();
                assert.ok(await option.isDisabled());
                assert.equal(await option.isChecked(), false);
                assert.ok(await row.locator('.metadata-organizer-requirements').isVisible());
                await native.click();
                assert.ok(await option.isEnabled());
                assert.equal(await option.isChecked(), false);
                await row.locator('label').click();
            }
            await page.locator('#chkSaveLocal').locator('..').click();
            const saved = page.waitForResponse(r => r.url().endsWith('/Library/VirtualFolders/LibraryOptions') && r.request().method() === 'POST');
            await page.getByRole('button', { name: 'OK', exact: true }).click();
            assert.equal((await saved).status(), 204);
            assert.deepEqual((await control()).LibraryOptions.MetadataSavers, ['Nfo']);
        } finally {
            await save(library.LibraryOptions);
        }
    } finally {
        await browser.close();
    }
}

verify().then(() => console.log('API matrix and both live checkbox dependencies passed.')).catch(error => {
    console.error(error);
    process.exitCode = 1;
});
