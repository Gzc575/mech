// Use the official bb954a6e7a39 checkout and its deployed index-CNe9Z7ST.css.
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { createHash } = require('node:crypto');
const runtime = path.resolve(process.argv[2]);
const upstream = path.resolve(process.argv[3]);
const stylesheet = path.resolve(process.argv[4]);
const { build } = require(path.join(runtime, 'node_modules', 'esbuild'));
const { parse, compileScript } = require(path.join(runtime, 'node_modules', '@vue', 'compiler-sfc'));

async function main() {
  const revision = execFileSync('git', ['-C', upstream, 'rev-parse', 'HEAD'], { encoding: 'utf8' }).trim();
  if (revision !== 'bb954a6e7a3935274fe316557afda8b9d7f13f78') throw Error('Wrong LiquidGlass-Vue revision');
  const output = await build({
    entryPoints: [path.join(__dirname, 'desktop-controls.js')],
    nodePaths: [path.join(runtime, 'node_modules')],
    bundle: true, write: false, format: 'iife', platform: 'browser', target: 'chrome112',
    minify: true, legalComments: 'inline',
    define: { __VUE_OPTIONS_API__: 'true', __VUE_PROD_DEVTOOLS__: 'false', __VUE_PROD_HYDRATION_MISMATCH_DETAILS__: 'false' },
    plugins: [{ name: 'official-liquidglass', setup(plugin) {
      plugin.onResolve({ filter: /^liquidglass\// }, args => ({
        path: path.join(upstream, 'src', 'components', args.path.slice('liquidglass/'.length))
      }));
      plugin.onLoad({ filter: /\.vue$/ }, args => {
        const { descriptor, errors } = parse(fs.readFileSync(args.path, 'utf8'), { filename: args.path });
        if (errors.length) throw Error(errors.join('\n'));
        const id = createHash('sha256').update(path.basename(args.path)).digest('hex').slice(0, 8);
        const script = compileScript(descriptor, { id, inlineTemplate: true, isProd: true, fs: {
          fileExists: fs.existsSync, readFile: name => fs.readFileSync(name, 'utf8'), realpath: fs.realpathSync
        } });
        return { contents: script.content, loader: 'ts', resolveDir: path.dirname(args.path) };
      });
    }}]
  });
  const css = fs.readFileSync(stylesheet, 'utf8');
  const js = output.outputFiles[0].text.replace(/<\/script/ig, '<\\/script');
  const notices = [
    path.join(upstream, 'LICENSE'), path.join(upstream, 'LICENSE.upstream'),
    ...['vue', '@ui-sdk/core', '@ui-sdk/vue'].map(name => path.join(runtime, 'node_modules', name, 'LICENSE'))
  ].map(name => fs.readFileSync(name, 'utf8')).join('\n\n').replace(/-->/g, '-- >');
  fs.writeFileSync(path.join(__dirname, '..', '..', '界面', '液态玻璃控件.html'), `<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>MECH-GZC</title>
<style>${css}</style>
<style>
html,body{margin:0;width:100%;overflow:hidden;background:transparent}
body{color:#171720}
.control-stack{display:grid;justify-items:start;gap:8px;padding:10px;box-sizing:border-box;position:relative;isolation:isolate;border-radius:14px;background:#ebebed}
.control-row{display:flex;flex-wrap:wrap;align-items:start}
.control-stack:empty{padding:0}
.dark .control-stack{background:#182332;color:white}
.date-field{display:grid;justify-items:center;gap:4px;font-size:13px}
</style></head>
<body><div id="mount"></div>
<!-- LiquidGlass-Vue ${revision}
${notices}
--><script>${js}</script></body></html>`);
}
main().catch(error => { console.error(error); process.exitCode = 1; });
