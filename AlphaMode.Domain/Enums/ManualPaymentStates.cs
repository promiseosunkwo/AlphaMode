namespace AlphaMode.Domain.Enums;

public enum ReceivingBankAccountStatus { Disabled = 0, Active = 1, Archived = 2 }
public enum ManualTransferStatus { AwaitingTransfer = 0, Submitted = 1, NeedsInformation = 2, Verified = 3, Rejected = 4, Expired = 5, Cancelled = 6 }
public enum ManualPaymentFulfilmentStatus { Pending = 0, Registered = 1, ReconciliationRequired = 2, Closed = 3 }
public enum ManualPaymentDecisionKind { Approve = 0, Reject = 1, RequestInformation = 2, MarkRefundRequired = 3, RecordResolution = 4 }
