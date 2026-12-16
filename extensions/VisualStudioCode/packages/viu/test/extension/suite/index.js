// Entry point the extension host calls with `run()`. The suite is a handful of ordered smoke
// checks, so it runs them itself rather than pulling in a test framework.
'use strict';

const smokeTests = require('./smoke.js');

async function run() {
    const failures = [];
    for (const [name, body] of smokeTests) {
        try {
            await body();
            console.log(`  ok   ${name}`);
        } catch (error) {
            failures.push(name);
            console.error(`  FAIL ${name}`);
            console.error(error);
        }
    }

    if (failures.length > 0) {
        throw new Error(`${failures.length} of ${smokeTests.length} extension smoke tests failed: ${failures.join('; ')}`);
    }
}

module.exports = { run };
