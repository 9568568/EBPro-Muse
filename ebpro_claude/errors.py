"""结构化错误：门禁拒绝时说明缺什么、为什么拒绝，绝不猜测生成。"""


class EBProError(Exception):
    code = "ebpro_error"

    def __init__(self, message, detail=None):
        super().__init__(message)
        self.message = message
        self.detail = detail or {}

    def to_dict(self):
        return {"error": self.code, "message": self.message, "detail": self.detail}


class ProfileMismatch(EBProError):
    code = "profile_mismatch"


class LosslessGateFailed(EBProError):
    code = "lossless_gate_failed"


class PlanHashMismatch(EBProError):
    code = "plan_hash_mismatch"


class ConfirmationRequired(EBProError):
    code = "confirmation_required"


class EngineUnavailable(EBProError):
    code = "engine_unavailable"


class ValidationError(EBProError):
    code = "validation_error"
