import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

// 运行宿主实际发送的初始化脚本，仅将动态导入替换为内存中的模块。
const source = readFileSync(new URL('../src/StrongholdAssistant.Host/HostApi.SklandGuides.cs', import.meta.url), 'utf8');
const [, body] = source.match(/GuideInitializeScript = """\r?\n([\s\S]*?)\r?\n *""";/);
const AsyncFunction = (async () => {}).constructor;
const initialize = new AsyncFunction('performance', 'window', 'loadModule', body.replaceAll('import(', 'loadModule('));

function run(directory, serviceExports, authExports) {
    const base = 'https://assets.skland.com/_static_assets/' + directory + '/';
    const modules = new Map([
        [base + 'dist-first.js', { t: { getGuideList() {} } }],
        [base + 'dist-guides.js', serviceExports],
        [base + 'entry_index-app.js', authExports],
    ]);
    const names = [...modules.keys()];
    const entries = [...names.map(url => url.replace('assets.skland.com', 'example.org')), ...names];
    const performance = { getEntriesByType: () => entries.map(name => ({ name })) };
    return initialize(performance, {}, url => {
        assert.ok(modules.has(url), '只能导入森空岛静态资源');
        return modules.get(url);
    });
}

const resources = { factionMap: { a: { id: 'a' } }, strategyIds: [] };
const service = {
    getGuideList() {},
    getCacheKey: () => 's1',
    currentSeasonId: 's1',
    staticInfoCache: new Map([['s1', resources]]),
};

for (const [directory, serviceName, authName, loggedIn] of [
    ['game-tools', 't', 'n', true],
    ['game-tools-arknights', 't', 't', false],
    ['game-tools-arknights', 'otherService', 'otherAuth', true],
]) {
    test(directory + ' / ' + serviceName + ' / ' + authName, async () => {
        let ready = false;
        const auth = { async ready() { ready = true; }, get isLogin() { assert.ok(ready); return loggedIn; } };
        const exports = {
            n() {},
            unrelated: { get ready() { throw new Error('无关导出的访问器'); } },
            [authName]: auth,
        };
        const result = await run(directory, { [serviceName]: service }, exports);
        assert.deepEqual(result, { seasonId: 's1', factions: [{ id: 'a' }], strategyIds: [], loggedIn });
    });
}

test('缺少完整的模块导出时返回对应错误', async () => {
    await assert.rejects(run('game-tools', { t: { getGuideList() {} } }, {}), /GuideServiceUnavailable/);
    await assert.rejects(run('game-tools-arknights', { t: service }, { n() {}, t: { ready() {} } }), /GuideAuthUnavailable/);
});
