using Shared.Models.DataTransferObjects;
using Client.Core.Users;

namespace Client.Api.Mappers;

internal static class UserMapper
{
    public static UserRelation ToModel(this UserRelationDTO dto) => new(dto.User.ToModel(), dto.IsContact, dto.IsBlocked);

    public static UserModel ToModel(this UserDTO dto)
    {
        if (dto == null)
            throw new ArgumentNullException(nameof(dto));

        return new UserModel
        {
            Id = dto.Id,
            CoordinatorInstanceId = dto.CoordinatorInstanceId,
            Username = dto.Username,
            Kind = dto.Kind,
            OwnerUserId = dto.OwnerUserId,
            Ip = dto.Ip,
            RegionName = dto.RegionName,
            RegionCode = dto.RegionCode,
            DisplayName = dto.DisplayName,
            Prefix = dto.Prefix,
            AvatarUrl = dto.AvatarUrl,
            State = dto.State,
            FrozenUntil = dto.FrozenUntil,
            Status = dto.Status,
            Device = dto.Device is { } device
                ? new UserDeviceModel(device.Platform, device.OsVersion, device.Architecture, device.AppVersion)
                : null,
            FirstConnectionTime = dto.FirstConnectedAt,
            LastConnectionTime = dto.LastConnectedAt,
            RoleIds = dto.RoleIds
        };
    }
}
