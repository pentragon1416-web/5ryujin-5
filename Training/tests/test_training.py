import json
import copy
import math
import random
import sys
import tempfile
import unittest
from pathlib import Path


TRAINING_DIR = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TRAINING_DIR))

from model import MOVE_FEATURE_COUNT, STATE_FEATURE_COUNT, PolicyValueModel  # noqa: E402
from train import collect_input_paths, load_dataset, load_datasets, save_model, train  # noqa: E402


def dense_reference_step(model, state, moves, targets, value_target, rate, l2):
    """高速化前の、各手について全入力を計算する参照実装。"""
    raw, value_hidden = model.value.forward(state)
    value = math.tanh(raw)
    model._apply_single_gradient(
        model.value, state, value_hidden,
        2.0 * (value - value_target) * (1.0 - value**2), rate, l2,
    )
    inputs = [[*state, *move] for move in moves]
    predictions = [model.policy.forward(features) for features in inputs]
    logits = [prediction[0] for prediction in predictions]
    exponentials = [math.exp(logit - max(logits)) for logit in logits]
    probabilities = [x / sum(exponentials) for x in exponentials]
    deltas = [p - t for p, t in zip(probabilities, targets)]
    network = model.policy
    input_gradient = [0.0] * len(network.input_weights)
    bias_gradient = [0.0] * network.hidden_size
    output_gradient = [0.0] * network.hidden_size
    for features, (_, hidden), delta in zip(inputs, predictions, deltas):
        for index in range(network.hidden_size):
            output_gradient[index] += delta * hidden[index]
            hidden_delta = delta * network.output_weights[index] * (1.0 - hidden[index] ** 2)
            bias_gradient[index] += hidden_delta
            offset = index * network.input_size
            for feature_index, feature in enumerate(features):
                input_gradient[offset + feature_index] += hidden_delta * feature
    for index, gradient in enumerate(input_gradient):
        network.input_weights[index] -= rate * (gradient + l2 * network.input_weights[index])
    for index in range(network.hidden_size):
        network.hidden_bias[index] -= rate * bias_gradient[index]
        network.output_weights[index] -= rate * (
            output_gradient[index] + l2 * network.output_weights[index]
        )
    network.output_bias -= rate * sum(deltas)
    policy_loss = -sum(t * math.log(max(1e-15, p)) for p, t in zip(probabilities, targets))
    return policy_loss, (value - value_target) ** 2


class TrainingTests(unittest.TestCase):
    def test_shared_state_optimization_matches_dense_prediction_and_updates(self) -> None:
        rng = random.Random(452)
        for hidden_size, move_count in [(1, 1), (3, 7), (16, 30), (3, 0)]:
            with self.subTest(hidden_size=hidden_size, moves=move_count):
                model = PolicyValueModel(hidden_size, 127)
                reference = copy.deepcopy(model)
                for step in range(4):
                    state = [rng.uniform(-1, 1) if i % 3 else 0.0 for i in range(STATE_FEATURE_COUNT)]
                    moves = [[rng.uniform(-1, 1) for _ in range(MOVE_FEATURE_COUNT)]
                             for _ in range(move_count)]
                    if move_count > 1:
                        moves[-1] = moves[0][:]  # 同一特徴量と正解確率0も含める。
                    targets = [float(i == 0) for i in range(move_count)]
                    _, predicted = model.predict(state, moves)
                    logits = [reference.policy.forward([*state, *move])[0] for move in moves]
                    exponentials = [math.exp(x - max(logits)) for x in logits]
                    expected = [x / sum(exponentials) for x in exponentials]
                    for actual, wanted in zip(predicted, expected):
                        self.assertAlmostEqual(actual, wanted, delta=1e-12)
                    actual_loss = model.train_sample(state, moves, targets, (-1.0)**step, .002, 1e-6)
                    wanted_loss = dense_reference_step(
                        reference, state, moves, targets, (-1.0)**step, .002, 1e-6,
                    )
                    for actual, wanted in zip(actual_loss, wanted_loss):
                        self.assertAlmostEqual(actual, wanted, delta=1e-12)
                    for name in ("value", "policy"):
                        actual_network, wanted_network = getattr(model, name), getattr(reference, name)
                        for field in ("input_weights", "hidden_bias", "output_weights"):
                            self.assertLessEqual(max(abs(a - b) for a, b in zip(
                                getattr(actual_network, field), getattr(wanted_network, field))), 1e-12)
                        self.assertAlmostEqual(actual_network.output_bias,
                                               wanted_network.output_bias, delta=1e-12)

    def test_zero_visit_move_participates_in_policy_training(self) -> None:
        # 旧形式では省かれた3番目の手を含めると、その過大な予測も修正される。
        model = PolicyValueModel(1, 1)
        model.policy.input_weights = [0.0] * len(model.policy.input_weights)
        model.policy.hidden_bias = [0.0]
        model.policy.output_weights = [5.0]
        model.policy.output_bias = 0.0
        model.policy.input_weights[STATE_FEATURE_COUNT] = 10.0
        state = [0.0] * STATE_FEATURE_COUNT
        moves = [[0.0] * MOVE_FEATURE_COUNT for _ in range(3)]
        moves[2][0] = 1.0
        value, before = model.predict(state, moves)
        self.assertGreater(before[2], 0.98)
        model.train_sample(state, moves, [0.5, 0.5, 0.0], value, 0.002, 0.0)
        _, after = model.predict(state, moves)
        self.assertLess(after[2], before[2])

    def test_tiny_dataset_can_be_overfit_and_model_contains_verification(self) -> None:
        samples = []
        for index in range(4):
            state = [0.0] * STATE_FEATURE_COUNT
            state[384 + index] = 1.0
            first = [0.0] * MOVE_FEATURE_COUNT
            second = [0.0] * MOVE_FEATURE_COUNT
            first[1 + index] = 1.0
            second[1 + index + 4] = 1.0
            samples.append(
                {
                    "state": state,
                    "moves": [first, second],
                    "targets": [1.0, 0.0] if index % 2 == 0 else [0.0, 1.0],
                    "value": 1.0 if index < 2 else -1.0,
                }
            )

        model, initial, final = train(samples, 12, 350, 0.04, 0.0, 123)
        self.assertLess(sum(final), sum(initial) * 0.25)

        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "model.json"
            save_model(path, model, samples, "test-model", 123, 350, 0.04, 0.0)
            value = json.loads(path.read_text(encoding="utf-8"))
            self.assertEqual(value["modelVersion"], "goryujin-policy-value-v1")
            self.assertEqual(len(value["verification"]["state"]), STATE_FEATURE_COUNT)
            self.assertEqual(len(value["verification"]["policy"]), 2)

    def test_dataset_versions_are_checked(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "bad.jsonl"
            path.write_text(
                json.dumps({"recordType": "metadata", "formatVersion": 999}) + "\n",
                encoding="utf-8",
            )
            with self.assertRaises(ValueError):
                load_dataset(path)

    def test_saved_model_can_be_loaded_as_checkpoint_and_trained_again(self) -> None:
        state = [0.0] * STATE_FEATURE_COUNT
        moves = [[0.0] * MOVE_FEATURE_COUNT, [0.0] * MOVE_FEATURE_COUNT]
        moves[0][0] = 1.0
        moves[1][1] = 1.0
        samples = [{"state": state, "moves": moves, "targets": [1.0, 0.0], "value": 1.0}]
        original, _, _ = train(samples, 4, 2, 0.01, 0.0, 10)

        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "checkpoint.json"
            save_model(path, original, samples, "checkpoint", 10, 2, 0.01, 0.0)
            payload = json.loads(path.read_text(encoding="utf-8"))
            checkpoint = PolicyValueModel.from_dict(payload)
            before = checkpoint.predict(state, moves)
            resumed, _, _ = train(samples, 4, 3, 0.01, 0.0, 20, checkpoint)
            after = resumed.predict(state, moves)

            self.assertEqual(checkpoint.hidden_size, 4)
            self.assertNotEqual(before, after)

    def test_multiple_training_files_and_directory_are_combined(self) -> None:
        metadata = {
            "recordType": "metadata",
            "formatVersion": 1,
            "trainingDataVersion": "goryujin-training-data-v1",
            "rulesVersion": "goryujin-rules-v1",
            "stateVersion": "goryujin-state-v1",
            "actionVersion": "goryujin-action-v1",
            "stateFeatureCount": STATE_FEATURE_COUNT,
            "moveFeatureCount": MOVE_FEATURE_COUNT,
        }
        sample = {
            "recordType": "sample",
            "state": [0.0] * STATE_FEATURE_COUNT,
            "policy": [
                {"move": [0.0] * MOVE_FEATURE_COUNT, "probability": 1.0},
            ],
            "value": 1,
            "source": "human",
        }

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            primary = root / "selfplay.jsonl"
            human_directory = root / "human"
            human_directory.mkdir()
            human = human_directory / "human_1.jsonl"
            contents = "\n".join((json.dumps(metadata), json.dumps(sample))) + "\n"
            primary.write_text(contents, encoding="utf-8")
            human.write_text(contents, encoding="utf-8")

            paths = collect_input_paths(primary, [], [human_directory])
            samples = load_datasets(paths)

            self.assertEqual(paths, [primary.resolve(), human.resolve()])
            self.assertEqual(len(samples), 2)


if __name__ == "__main__":
    unittest.main()
