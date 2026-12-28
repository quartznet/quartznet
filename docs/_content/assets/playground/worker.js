// Runs Quartz.NET, compiled to WebAssembly from src/Quartz.Documentation.Playground, away from the page.
// Page -> worker: { id, expression, unix, timeZone }. Worker -> page: { ready }, { failed } or { id, preview }.

// Only dotnet.js keeps its name between two versions of the site. Asking the server for it first means that it names
// the files that are there, and not those of the version in the browser's cache.
const runtime = new URL("./_framework/dotnet.js", import.meta.url);
const quartz = (async () => {
  await fetch(runtime, { cache: "no-cache" });
  const { dotnet } = await import(runtime);
  const { getAssemblyExports, getConfig } = await dotnet.create();
  const exports = await getAssemblyExports(getConfig().mainAssemblyName);
  return exports.Quartz.Documentation.Playground.Program;
})();

quartz.then(() => postMessage({ ready: true }), error => postMessage({ failed: String(error?.message ?? error) }));

// Not `onmessage =`: dotnet.js takes a worker that has set it for one of its own threads, and never starts.
addEventListener("message", async ({ data }) => {
  try {
    const program = await quartz;
    postMessage({ id: data.id, preview: JSON.parse(program.Preview(data.expression, data.unix, data.timeZone)) });
  } catch (error) {
    postMessage({ failed: String(error?.message ?? error) });
  }
});
