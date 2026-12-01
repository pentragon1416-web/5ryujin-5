"""五竜陣の小型方策・価値モデル。外部パッケージには依存しません。"""

from __future__ import annotations

import math
import random
from dataclasses import dataclass
from typing import Iterable, Sequence


STATE_FEATURE_COUNT = 393
MOVE_FEATURE_COUNT = 21


def _softmax(logits: Sequence[float]) -> list[float]:
    if not logits:
        return []
    maximum = max(logits)
    values = [math.exp(value - maximum) for value in logits]
    total = sum(values)
    return [value / total for value in values]


@dataclass
class Network:
    input_size: int
    hidden_size: int
    input_weights: list[float]
    hidden_bias: list[float]
    output_weights: list[float]
    output_bias: float

    @classmethod
    def create(cls, input_size: int, hidden_size: int, rng: random.Random) -> "Network":
        limit = math.sqrt(6.0 / (input_size + hidden_size))
        return cls(
            input_size=input_size,
            hidden_size=hidden_size,
            input_weights=[rng.uniform(-limit, limit) for _ in range(input_size * hidden_size)],
            hidden_bias=[0.0] * hidden_size,
            output_weights=[rng.uniform(-limit, limit) for _ in range(hidden_size)],
            output_bias=0.0,
        )

    def forward(self, inputs: Sequence[float]) -> tuple[float, list[float]]:
        if len(inputs) != self.input_size:
            raise ValueError(f"入力特徴量は{self.input_size}個必要です。")
        hidden: list[float] = []
        for hidden_index in range(self.hidden_size):
            offset = hidden_index * self.input_size
            total = self.hidden_bias[hidden_index]
            for input_index, value in enumerate(inputs):
                total += self.input_weights[offset + input_index] * value
            hidden.append(math.tanh(total))
        output = self.output_bias + sum(
            weight * value for weight, value in zip(self.output_weights, hidden)
        )
        return output, hidden

    def as_dict(self) -> dict:
        return {
            "inputWeights": self.input_weights,
            "hiddenBias": self.hidden_bias,
            "outputWeights": self.output_weights,
            "outputBias": self.output_bias,
        }

    @classmethod
    def from_dict(
        cls,
        value: dict,
        input_size: int,
        hidden_size: int,
        name: str,
    ) -> "Network":
        def vector(field: str, size: int) -> list[float]:
            source = value.get(field)
            if not isinstance(source, list) or len(source) != size:
                raise ValueError(f"{name}.{field}は{size}個の配列である必要があります。")
            result = [float(item) for item in source]
            if not all(math.isfinite(item) for item in result):
                raise ValueError(f"{name}.{field}に有限でない数値があります。")
            return result

        output_bias = float(value.get("outputBias"))
        if not math.isfinite(output_bias):
            raise ValueError(f"{name}.outputBiasに有限でない数値があります。")
        return cls(
            input_size=input_size,
            hidden_size=hidden_size,
            input_weights=vector("inputWeights", input_size * hidden_size),
            hidden_bias=vector("hiddenBias", hidden_size),
            output_weights=vector("outputWeights", hidden_size),
            output_bias=output_bias,
        )


class PolicyValueModel:
    def __init__(self, hidden_size: int, seed: int) -> None:
        if hidden_size <= 0:
            raise ValueError("hidden_sizeは1以上で指定してください。")
        rng = random.Random(seed)
        self.hidden_size = hidden_size
        self.value = Network.create(STATE_FEATURE_COUNT, hidden_size, rng)
        self.policy = Network.create(STATE_FEATURE_COUNT + MOVE_FEATURE_COUNT, hidden_size, rng)

    @classmethod
    def from_dict(cls, payload: dict) -> "PolicyValueModel":
        hidden_size = int(payload.get("hiddenSize", 0))
        if hidden_size <= 0:
            raise ValueError("hiddenSizeは1以上である必要があります。")
        model = cls.__new__(cls)
        model.hidden_size = hidden_size
        model.value = Network.from_dict(
            payload.get("value", {}), STATE_FEATURE_COUNT, hidden_size, "value"
        )
        model.policy = Network.from_dict(
            payload.get("policy", {}),
            STATE_FEATURE_COUNT + MOVE_FEATURE_COUNT,
            hidden_size,
            "policy",
        )
        return model

    def predict(
        self,
        state: Sequence[float],
        moves: Sequence[Sequence[float]],
    ) -> tuple[float, list[float]]:
        raw_value, _ = self.value.forward(state)
        logits, _ = self._forward_policy(state, moves)
        return math.tanh(raw_value), _softmax(logits)

    def _forward_policy(
        self,
        state: Sequence[float],
        moves: Sequence[Sequence[float]],
    ) -> tuple[list[float], list[list[float]]]:
        """各手で共通の局面部分を一度だけ計算します。重みの更新をまたいで再利用しません。"""
        network = self.policy
        shared_totals: list[float] = []
        for hidden_index in range(network.hidden_size):
            offset = hidden_index * network.input_size
            total = network.hidden_bias[hidden_index]
            for index, value in enumerate(state):
                total += network.input_weights[offset + index] * value
            shared_totals.append(total)

        logits: list[float] = []
        hidden_values: list[list[float]] = []
        for move in moves:
            if len(state) + len(move) != network.input_size:
                raise ValueError(f"入力特徴量は{network.input_size}個必要です。")
            hidden: list[float] = []
            for hidden_index, shared_total in enumerate(shared_totals):
                offset = hidden_index * network.input_size + len(state)
                total = shared_total
                for index, value in enumerate(move):
                    total += network.input_weights[offset + index] * value
                hidden.append(math.tanh(total))
            logits.append(network.output_bias + sum(
                weight * value for weight, value in zip(network.output_weights, hidden)
            ))
            hidden_values.append(hidden)
        return logits, hidden_values

    def train_sample(
        self,
        state: Sequence[float],
        moves: Sequence[Sequence[float]],
        targets: Sequence[float],
        value_target: float,
        learning_rate: float,
        l2: float,
    ) -> tuple[float, float]:
        raw_value, value_hidden = self.value.forward(state)
        predicted_value = math.tanh(raw_value)
        value_loss = (predicted_value - value_target) ** 2
        value_delta = 2.0 * (predicted_value - value_target) * (1.0 - predicted_value**2)
        self._apply_single_gradient(
            self.value,
            state,
            value_hidden,
            value_delta,
            learning_rate,
            l2,
        )

        logits, policy_hidden = self._forward_policy(state, moves)
        probabilities = _softmax(logits)
        policy_loss = -sum(
            target * math.log(max(1e-15, probability))
            for target, probability in zip(targets, probabilities)
        )
        deltas = [probability - target for probability, target in zip(probabilities, targets)]
        self._apply_policy_gradients(
            state,
            moves,
            policy_hidden,
            deltas,
            learning_rate,
            l2,
        )
        return policy_loss, value_loss

    @staticmethod
    def _apply_single_gradient(
        network: Network,
        inputs: Sequence[float],
        hidden: Sequence[float],
        output_delta: float,
        learning_rate: float,
        l2: float,
    ) -> None:
        old_output_weights = list(network.output_weights)
        hidden_deltas = [
            output_delta * old_output_weights[index] * (1.0 - hidden[index] ** 2)
            for index in range(network.hidden_size)
        ]
        for index in range(network.hidden_size):
            gradient = output_delta * hidden[index] + l2 * network.output_weights[index]
            network.output_weights[index] -= learning_rate * gradient
        network.output_bias -= learning_rate * output_delta
        for hidden_index, hidden_delta in enumerate(hidden_deltas):
            offset = hidden_index * network.input_size
            for input_index, value in enumerate(inputs):
                weight_index = offset + input_index
                gradient = hidden_delta * value + l2 * network.input_weights[weight_index]
                network.input_weights[weight_index] -= learning_rate * gradient
            network.hidden_bias[hidden_index] -= learning_rate * hidden_delta

    def _apply_policy_gradients(
        self,
        state: Sequence[float],
        moves: Sequence[Sequence[float]],
        hidden_values: Sequence[Sequence[float]],
        output_deltas: Sequence[float],
        learning_rate: float,
        l2: float,
    ) -> None:
        network = self.policy
        input_gradient = [0.0] * len(network.input_weights)
        hidden_bias_gradient = [0.0] * network.hidden_size
        output_gradient = [0.0] * network.hidden_size
        output_bias_gradient = sum(output_deltas)
        old_output_weights = list(network.output_weights)

        for move, hidden, output_delta in zip(moves, hidden_values, output_deltas):
            for hidden_index in range(network.hidden_size):
                output_gradient[hidden_index] += output_delta * hidden[hidden_index]
                hidden_delta = (
                    output_delta
                    * old_output_weights[hidden_index]
                    * (1.0 - hidden[hidden_index] ** 2)
                )
                hidden_bias_gradient[hidden_index] += hidden_delta
                offset = hidden_index * network.input_size + len(state)
                for input_index, value in enumerate(move):
                    input_gradient[offset + input_index] += hidden_delta * value

        # 局面は全手で共通なので、隠れ層への勾配を合計してから掛けます。
        # 数学的には従来と同じ式です。加算順の違いによる丸め誤差はテストで確認します。
        for hidden_index, hidden_delta in enumerate(hidden_bias_gradient):
            offset = hidden_index * network.input_size
            for input_index, value in enumerate(state):
                input_gradient[offset + input_index] = hidden_delta * value

        for index in range(len(network.input_weights)):
            gradient = input_gradient[index] + l2 * network.input_weights[index]
            network.input_weights[index] -= learning_rate * gradient
        for index in range(network.hidden_size):
            network.hidden_bias[index] -= learning_rate * hidden_bias_gradient[index]
            gradient = output_gradient[index] + l2 * network.output_weights[index]
            network.output_weights[index] -= learning_rate * gradient
        network.output_bias -= learning_rate * output_bias_gradient


def average_loss(model: PolicyValueModel, samples: Iterable[dict]) -> tuple[float, float]:
    policy_total = 0.0
    value_total = 0.0
    count = 0
    for sample in samples:
        predicted_value, probabilities = model.predict(sample["state"], sample["moves"])
        policy_total += -sum(
            target * math.log(max(1e-15, probability))
            for target, probability in zip(sample["targets"], probabilities)
        )
        value_total += (predicted_value - sample["value"]) ** 2
        count += 1
    if count == 0:
        raise ValueError("学習サンプルがありません。")
    return policy_total / count, value_total / count
