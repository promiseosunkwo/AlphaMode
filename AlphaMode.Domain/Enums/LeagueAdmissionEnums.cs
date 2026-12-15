namespace AlphaMode.Domain.Enums;

public enum LeagueSeasonState { Draft = 0, Active = 1, Completed = 2 }
public enum LeagueTransferState { Pending = 0, Completed = 1, Cancelled = 2, Expired = 3 }

public enum LeagueAdmissionMode { OpenRegistration = 0, QualificationBased = 1, AdminManaged = 2, Hybrid = 3 }
public enum LeagueAdmissionSource { OpenRegistration = 0, Qualification = 1, DirectSelection = 2, Transfer = 3 }
public enum LeagueMembershipState { PendingAdmission = 0, Active = 1, Ended = 2 }
public enum LeagueInvitationState { Pending = 0, Accepted = 1, Declined = 2, Expired = 3, Superseded = 4 }

public enum LeagueQualificationRunState { ReviewRequired = 0, Captured = 1, Superseded = 2 }
