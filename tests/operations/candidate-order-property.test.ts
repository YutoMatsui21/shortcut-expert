import assert from "node:assert/strict";
import { test } from "node:test";
import * as fc from "fast-check";
import { CandidateOrder } from "../../src/core/candidate-order.ts";
import { independentFixture } from "../support/independent-results.ts";

test("candidate sequence only advances within an observation session", () => {
  fc.assert(
    fc.property(
      fc.array(fc.integer({ min: 0, max: 32 }), {
        minLength: 1,
        maxLength: 40,
      }),
      (sequences) => {
        const order = new CandidateOrder();
        const fixture = independentFixture();
        const expected = sequences.map(
          (sequence, index) =>
            sequence > Math.max(0, ...sequences.slice(0, index)),
        );

        for (let session = 0; session < 2; session++) {
          order.reset();
          const actual = sequences.map((sequence, index) =>
            order.accept({ ...fixture, sequence, transaction: index + 1 }),
          );
          assert.deepEqual(actual, expected);
        }
      },
    ),
    { numRuns: 150 },
  );
});

test("out-of-order and replayed transactions respect the session history", () => {
  const transaction = fc.oneof(
    fc.integer({ min: 0, max: 32 }),
    fc.constantFrom(4095, 4096, 4097, 4098, 8192, 8193),
  );

  fc.assert(
    fc.property(
      fc.array(fc.array(transaction, { minLength: 1, maxLength: 40 }), {
        minLength: 2,
        maxLength: 4,
      }),
      (sessions) => {
        const order = new CandidateOrder();
        const fixture = independentFixture();

        for (const transactions of sessions) {
          order.reset();
          // Keep the entire accepted history as the reference model, rather
          // than reproducing the production implementation's bounded eviction.
          const history: number[] = [];
          for (const [index, id] of transactions.entries()) {
            const expected =
              id > 0 &&
              !history.includes(id) &&
              id > Math.max(0, ...history) - 4096;
            assert.equal(
              order.accept({
                ...fixture,
                sequence: index + 1,
                transaction: id,
              }),
              expected,
            );
            if (expected) history.push(id);
          }
        }
      },
    ),
    { numRuns: 150 },
  );
});

test("stale and duplicate transactions consume their sequence until reset", () => {
  fc.assert(
    fc.property(fc.integer({ min: 1, max: 10000 }), (first) => {
      const order = new CandidateOrder();
      const fixture = independentFixture();
      const at = (sequence: number, transaction: number) =>
        order.accept({ ...fixture, sequence, transaction });

      assert.equal(at(1, first + 4096), true);
      assert.equal(at(2, first + 1), true);
      assert.equal(at(3, first), false);
      assert.equal(at(3, first + 2), false);
      assert.equal(at(4, first + 1), false);
      assert.equal(at(4, first + 3), false);
      order.reset();
      assert.equal(at(1, first), true);
    }),
    { numRuns: 100 },
  );
});
