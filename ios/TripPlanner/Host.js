// JavaScriptCore supplies ECMAScript. The app supplies UUIDs, UTF-8 lengths and URL parsing.
globalThis.crypto = { randomUUID: nativeUUID };
globalThis.TextEncoder = class {
    encode(s) { return { length: nativeLength(s) }; }
};
globalThis.URL = class {
    constructor(s) {
        this.hostname = nativeHost(s);
        this.protocol = s.split(":")[0].toLowerCase() + ":";
    }
};
function tripInvoke(method, raw) {
    const args = JSON.parse(raw);
    if (method === "reportDetails") {
        const [project, costs, notes] = args;
        return JSON.stringify(Object.fromEntries(project.days.flatMap(day =>
            day.items.map(item => [item.id, TripModel.details(project, item, costs, notes)]))));
    }
    return JSON.stringify(TripModel[method](...args));
}
