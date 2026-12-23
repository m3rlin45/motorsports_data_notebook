using System.Text.Json.Serialization;

namespace InfernoCloud.Client;

// The requests and answers as the services write them. An answer may hold more than its record names, so that a
// service can add to it; what the record names must be there.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Empty))]
[JsonSerializable(typeof(ErrorAnswer))]
[JsonSerializable(typeof(InvitationToOpen))]
[JsonSerializable(typeof(OpenedInvitation))]
[JsonSerializable(typeof(InvitationToAccept))]
[JsonSerializable(typeof(AcceptedInvitation))]
[JsonSerializable(typeof(Ceremony))]
[JsonSerializable(typeof(CeremonyToFinish))]
[JsonSerializable(typeof(SignedInAccount))]
[JsonSerializable(typeof(TeamToPick))]
[JsonSerializable(typeof(PassGiven))]
[JsonSerializable(typeof(CodeToMake))]
[JsonSerializable(typeof(CodeGiven))]
[JsonSerializable(typeof(MemberToInvite))]
[JsonSerializable(typeof(UploaderToApprove))]
[JsonSerializable(typeof(UploaderToRevoke))]
[JsonSerializable(typeof(MembersToRead))]
[JsonSerializable(typeof(MembersRead))]
[JsonSerializable(typeof(MemberToRemove))]
[JsonSerializable(typeof(InvitationToRevoke))]
[JsonSerializable(typeof(RecoveryToAsk))]
[JsonSerializable(typeof(RecoveryToOpen))]
[JsonSerializable(typeof(RecoveryToFinish))]
[JsonSerializable(typeof(CodeToRedeem))]
[JsonSerializable(typeof(MarkGiven))]
[JsonSerializable(typeof(SessionRead))]
[JsonSerializable(typeof(FileToUpload))]
[JsonSerializable(typeof(FileUpload))]
[JsonSerializable(typeof(FileNamed))]
[JsonSerializable(typeof(FilesToList))]
[JsonSerializable(typeof(FilePage))]
internal sealed partial class ClientJson : JsonSerializerContext;
