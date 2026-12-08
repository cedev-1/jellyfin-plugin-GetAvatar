using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Mail;
using System.Net.Mime;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.GetAvatar.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.GetAvatar.Controllers
{
    /// <summary>
    /// API controller for managing avatars.
    /// </summary>
    [ApiController]
    [Route("GetAvatar")]
    [Authorize]
    public class AvatarController : ControllerBase
    {
        private readonly AvatarService _avatarService;
        private readonly OnlinePackService _onlinePackService;
        private readonly GravatarService _gravatarService;
        private readonly ImmichService _immichService;
        private readonly IUserManager _userManager;
        private readonly ILogger<AvatarController> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="AvatarController"/> class.
        /// </summary>
        /// <param name="avatarService">The avatar service.</param>
        /// <param name="onlinePackService">The online pack service.</param>
        /// <param name="gravatarService">The Gravatar service.</param>
        /// <param name="immichService">The Immich service.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="logger">The logger instance.</param>
        public AvatarController(
            AvatarService avatarService,
            OnlinePackService onlinePackService,
            GravatarService gravatarService,
            ImmichService immichService,
            IUserManager userManager,
            ILogger<AvatarController> logger)
        {
            _avatarService = avatarService;
            _onlinePackService = onlinePackService;
            _gravatarService = gravatarService;
            _immichService = immichService;
            _userManager = userManager;
            _logger = logger;
        }

        /// <summary>
        /// Gets the client-side JavaScript for avatar selection.
        /// </summary>
        /// <returns>The JavaScript file.</returns>
        [HttpGet("ClientScript")]
        [AllowAnonymous]
        public IActionResult GetClientScript()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = "Jellyfin.Plugin.GetAvatar.Configuration.Web.clientScript.js";

            var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                _logger.LogError("Client script resource not found: {ResourceName}", resourceName);
                return NotFound();
            }

            return File(stream, "application/javascript");
        }

        /// <summary>
        /// Gets all available avatars.
        /// </summary>
        /// <returns>List of available avatars.</returns>
        [HttpGet("Avatars")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public ActionResult<IEnumerable<object>> GetAvatars()
        {
            try
            {
                _logger.LogInformation("GetAvatars endpoint called");
                var avatars = _avatarService.GetAvailableAvatars();
                _logger.LogInformation("Retrieved {Count} avatars", avatars.Count);
                return Ok(avatars
                    .Where(a => a != null)
                    .Select(a => new
                    {
                        a.Id,
                        a.Name,
                        a.FileName,
                        a.DateAdded,
                        Category = a.Category ?? string.Empty,
                        Url = $"/GetAvatar/Image/{a.Id}"
                    }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get avatars");
                return StatusCode(500, "Failed to retrieve avatars");
            }
        }

        /// <summary>
        /// Gets an avatar image.
        /// </summary>
        /// <param name="avatarId">The avatar ID.</param>
        /// <returns>The avatar image.</returns>
        [HttpGet("Image/{avatarId}")]
        [AllowAnonymous]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public IActionResult GetAvatarImage(string avatarId)
        {
            try
            {
                var avatarPath = _avatarService.GetAvatarPath(avatarId);
                if (avatarPath == null || !System.IO.File.Exists(avatarPath))
                {
                    return NotFound();
                }

                var extension = Path.GetExtension(avatarPath).ToLowerInvariant();
                var contentType = extension switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".gif" => "image/gif",
                    _ => "application/octet-stream"
                };

                // The file behind an avatar ID never changes, so browsers and proxies can keep it.
                var lastModified = new DateTimeOffset(System.IO.File.GetLastWriteTimeUtc(avatarPath), TimeSpan.Zero);
                var fileLength = new FileInfo(avatarPath).Length;
                var etag = new EntityTagHeaderValue("\"" + lastModified.ToUnixTimeSeconds().ToString("x", CultureInfo.InvariantCulture) + "-" + fileLength.ToString("x", CultureInfo.InvariantCulture) + "\"");
                Response.Headers[HeaderNames.CacheControl] = "public, max-age=31536000, immutable";
                return PhysicalFile(avatarPath, contentType, lastModified, etag);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get avatar image: {AvatarId}", avatarId);
                return StatusCode(500, "Failed to retrieve avatar image");
            }
        }

        /// <summary>
        /// Uploads a new avatar (admin only).
        /// </summary>
        /// <param name="file">The image file.</param>
        /// <param name="category">The optional category for the avatar.</param>
        /// <returns>The created avatar info.</returns>
        [HttpPost("Upload")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> UploadAvatar(IFormFile file, [FromQuery] string category = "")
        {
            try
            {
                if (file == null || file.Length == 0)
                {
                    return BadRequest("No file uploaded");
                }

                // Validate file type
                var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
                var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!allowedExtensions.Contains(extension))
                {
                    return BadRequest("Invalid file type. Only images are allowed.");
                }

                // Validate file size (max 5MB)
                if (file.Length > 5 * 1024 * 1024)
                {
                    return BadRequest("File size exceeds 5MB limit");
                }

                using var memoryStream = new MemoryStream();
                await file.CopyToAsync(memoryStream);
                var imageData = memoryStream.ToArray();

                var avatarInfo = await _avatarService.SaveAvatarAsync(file.FileName, imageData, category);

                return Ok(new
                {
                    avatarInfo.Id,
                    avatarInfo.Name,
                    avatarInfo.FileName,
                    avatarInfo.DateAdded,
                    Category = avatarInfo.Category ?? string.Empty,
                    Url = $"/GetAvatar/Image/{avatarInfo.Id}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to upload avatar");
                return StatusCode(500, "Failed to upload avatar");
            }
        }

        /// <summary>
        /// Deletes an avatar (admin only).
        /// </summary>
        /// <param name="avatarId">The avatar ID.</param>
        /// <returns>Status of deletion.</returns>
        [HttpDelete("Delete/{avatarId}")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult DeleteAvatar(string avatarId)
        {
            try
            {
                var success = _avatarService.DeleteAvatar(avatarId);
                if (!success)
                {
                    return NotFound();
                }

                return Ok(new { message = "Avatar deleted successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete avatar: {AvatarId}", avatarId);
                return StatusCode(500, "Failed to delete avatar");
            }
        }

        /// <summary>
        /// Gets the custom avatar for a specific user.
        /// </summary>
        /// <param name="userId">The user ID.</param>
        /// <returns>The user's custom avatar image.</returns>
        [HttpGet("UserAvatar/{userId}")]
        [AllowAnonymous]
        public IActionResult GetUserAvatar(string userId)
        {
            try
            {
                if (!Guid.TryParse(userId, out var userGuid))
                {
                    return BadRequest("Invalid user ID");
                }

                var avatarId = _avatarService.GetUserAvatarId(userGuid);
                if (string.IsNullOrEmpty(avatarId))
                {
                    return NotFound(new { message = "No custom avatar set for this user" });
                }

                var avatarPath = _avatarService.GetAvatarPath(avatarId);
                if (avatarPath == null || !System.IO.File.Exists(avatarPath))
                {
                    return NotFound(new { message = "Avatar file not found" });
                }

                var extension = Path.GetExtension(avatarPath).ToLowerInvariant();
                var contentType = extension switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".gif" => "image/gif",
                    _ => "application/octet-stream"
                };

                var image = System.IO.File.OpenRead(avatarPath);
                return File(image, contentType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get user avatar: {UserId}", userId);
                return StatusCode(500, "Failed to retrieve user avatar");
            }
        }

        /// <summary>
        /// Sets an avatar for the current user.
        /// </summary>
        /// <param name="request">The request containing the avatar ID.</param>
        /// <returns>Status of operation.</returns>
        [HttpPost("SetAvatar")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(string), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(string), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> SetUserAvatar([FromBody] SetAvatarRequest request)
        {
            try
            {
                if (string.IsNullOrEmpty(request.AvatarId))
                {
                    return BadRequest("Avatar ID is required");
                }

                var accessError = ResolveTargetUser(request.UserId, out var targetUserId);
                if (accessError != null)
                {
                    return accessError;
                }

                await _avatarService.SetUserAvatarAsync(targetUserId, request.AvatarId);

                return Ok(new { message = "Avatar set successfully" });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to set user avatar");
                return StatusCode(500, "Failed to set avatar");
            }
        }

        /// <summary>
        /// Gets the optional features available to the current user, the client API version and the plugin version.
        /// </summary>
        /// <returns>The enabled features and the versions.</returns>
        [HttpGet("Features")]
        [ProducesResponseType(typeof(GetAvatarFeaturesResponse), StatusCodes.Status200OK)]
        public IActionResult GetFeatures()
        {
            return Ok(new GetAvatarFeaturesResponse
            {
                GravatarEnabled = Plugin.Instance != null && Plugin.Config.EnableGravatar,
                ApiVersion = Plugin.ApiVersion,
                Version = Plugin.Instance?.Version.ToString() ?? string.Empty
            });
        }

        /// <summary>
        /// Imports the Gravatar of an email address as a user's profile image.
        /// The email address is only used to compute the Gravatar hash and is never stored or logged.
        /// </summary>
        /// <param name="request">The request containing the email address.</param>
        /// <returns>Status of operation.</returns>
        [HttpPost("Gravatar")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(string), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(string), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        [ProducesResponseType(typeof(string), StatusCodes.Status502BadGateway)]
        public async Task<IActionResult> ImportGravatar([FromBody] GravatarRequest request)
        {
            try
            {
                if (Plugin.Instance == null || !Plugin.Config.EnableGravatar)
                {
                    return StatusCode(403, "Gravatar import is disabled");
                }

                // Reject display-name forms such as "Name <user@example.com>": the hash must be computed on the bare address
                var email = request.Email?.Trim() ?? string.Empty;
                if (!MailAddress.TryCreate(email, out var parsedEmail) || parsedEmail.Address != email)
                {
                    return BadRequest("A valid email address is required");
                }

                var accessError = ResolveTargetUser(request.UserId, out var targetUserId);
                if (accessError != null)
                {
                    return accessError;
                }

                (byte[] Data, string Extension)? gravatar;
                try
                {
                    gravatar = await _gravatarService.DownloadAvatarAsync(email).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to download Gravatar for user {UserId}", targetUserId);
                    return StatusCode(502, "Could not retrieve the Gravatar");
                }

                if (gravatar == null)
                {
                    return NotFound("No Gravatar found for this email");
                }

                using var image = new MemoryStream(gravatar.Value.Data);
                await _avatarService.SetUserExternalAvatarAsync(targetUserId, image, gravatar.Value.Extension).ConfigureAwait(false);

                return Ok(new { message = "Gravatar imported successfully" });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to import Gravatar");
                return StatusCode(500, "Failed to import Gravatar");
            }
        }

        /// <summary>
        /// Removes the avatar from the current user (admin only).
        /// This clears the user's profile image without deleting the avatar from the pool.
        /// </summary>
        /// <param name="request">The request containing the user ID.</param>
        /// <returns>Status of operation.</returns>
        [HttpPost("RemoveUserAvatar")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> RemoveUserAvatar([FromBody] RemoveAvatarRequest request)
        {
            try
            {
                if (!Guid.TryParse(request.UserId, out var userId))
                {
                    return BadRequest("Invalid user ID");
                }

                var success = await _avatarService.RemoveUserAvatarAsync(userId);
                if (!success)
                {
                    return BadRequest("Failed to remove avatar from user");
                }

                return Ok(new { message = "Avatar removed from user successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove user avatar");
                return StatusCode(500, "Failed to remove avatar");
            }
        }

        /// <summary>
        /// Validates and repairs all user avatars (admin only).
        /// This checks if profile image files exist and re-applies avatars if missing.
        /// </summary>
        /// <returns>Validation results.</returns>
        [HttpPost("ValidateAvatars")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> ValidateAvatars()
        {
            try
            {
                _logger.LogInformation("Starting avatar validation (manual trigger)");
                var repairedCount = await _avatarService.ValidateUserAvatarsAsync();

                return Ok(new
                {
                    message = "Avatar validation completed",
                    repairedCount = repairedCount
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate avatars");
                return StatusCode(500, "Failed to validate avatars");
            }
        }

        /// <summary>
        /// Assigns a random avatar to every user who does not have one (admin only).
        /// Unlike the startup validation, this ignores the EnableAutoAssign setting so it can be
        /// triggered on demand from a script, an API key or the Webhook plugin.
        /// </summary>
        /// <returns>The number of users who received an avatar.</returns>
        [HttpPost("AssignMissing")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> AssignMissingAvatars()
        {
            try
            {
                _logger.LogInformation("Starting missing avatar assignment (manual trigger)");
                var assignedCount = await _avatarService.AssignMissingAvatarsAsync(force: true).ConfigureAwait(false);

                return Ok(new
                {
                    message = "Missing avatars assigned",
                    assignedCount
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to assign missing avatars");
                return StatusCode(500, "Failed to assign missing avatars");
            }
        }

        /// <summary>
        /// Cleans up orphaned profile image files (admin only).
        /// This removes old profile images that are no longer referenced.
        /// </summary>
        /// <returns>Cleanup results.</returns>
        [HttpPost("CleanupOrphans")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult CleanupOrphanedFiles()
        {
            try
            {
                _logger.LogInformation("Starting orphaned file cleanup (manual trigger)");
                var deletedCount = _avatarService.CleanOrphanedProfileImages();

                return Ok(new
                {
                    message = "Orphaned file cleanup completed",
                    deletedCount = deletedCount
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to cleanup orphaned files");
                return StatusCode(500, "Failed to cleanup orphaned files");
            }
        }

        /// <summary>
        /// Gets the status of user avatars (admin only).
        /// </summary>
        /// <returns>Status information for all users with avatars.</returns>
        [HttpGet("AvatarStatus")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult GetAvatarStatus()
        {
            try
            {
                var userStatuses = GetAllUsers().Select(user =>
                {
                    var avatarId = _avatarService.GetUserAvatarId(user.Id);
                    var profileImageExists = user.ProfileImage != null
                        && !string.IsNullOrEmpty(user.ProfileImage.Path)
                        && System.IO.File.Exists(user.ProfileImage.Path);
                    var status = avatarId != null && profileImageExists ? "ok" :
                                 avatarId != null ? "missing_file" :
                                 "no_avatar";
                    return new
                    {
                        userId = user.Id.ToString(),
                        username = user.Username,
                        avatarId,
                        hasProfileImage = user.ProfileImage != null,
                        profileImagePath = user.ProfileImage?.Path,
                        profileImageExists,
                        status
                    };
                }).ToList();

                return Ok(new
                {
                    totalUsers = userStatuses.Count,
                    usersWithAvatars = userStatuses.Count(u => u.avatarId != null),
                    usersWithMissingFiles = userStatuses.Count(u => u.status == "missing_file"),
                    users = userStatuses
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get avatar status");
                return StatusCode(500, "Failed to get avatar status");
            }
        }

        /// <summary>
        /// Gets plugin feature settings.
        /// </summary>
        /// <returns>Current feature settings.</returns>
        [HttpGet("Settings")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult GetSettings()
        {
            return Ok(new
            {
                enableAutoAssign = Plugin.Config.EnableAutoAssign,
                autoAssignCategories = Plugin.Config.AutoAssignCategories ?? new List<string>(),
                assignOnCreationCategories = Plugin.Config.AssignOnCreationCategories ?? new List<string>(),
                enableAssignOnUserCreation = Plugin.Config.EnableAssignOnUserCreation,
                enableGravatar = Plugin.Config.EnableGravatar,
                enableImmich = Plugin.Config.EnableImmich,
                enableImmichAlbums = Plugin.Config.EnableImmichAlbums,
                enableImmichUsers = Plugin.Config.EnableImmichUsers,
                immichUrl = Plugin.Config.ImmichUrl,
                immichConfigured = !string.IsNullOrEmpty(Plugin.Config.ImmichUrl) && !string.IsNullOrEmpty(Plugin.Config.ImmichApiKey)
            });
        }

        /// <summary>
        /// Updates plugin feature settings.
        /// </summary>
        /// <param name="request">The settings to update.</param>
        /// <returns>Status of operation.</returns>
        [HttpPost("Settings")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult UpdateSettings([FromBody] PluginSettingsRequest request)
        {
            if (Plugin.Instance == null)
            {
                return StatusCode(500, "Plugin not initialized");
            }

            var immichUrl = request.ImmichUrl?.Trim();
            if (!string.IsNullOrEmpty(immichUrl) && ImmichService.NormalizeUrl(immichUrl) == null)
            {
                return BadRequest("The Immich URL must be a valid http(s) URL");
            }

            var config = Plugin.Config;
            config.EnableAutoAssign = request.EnableAutoAssign;
            config.EnableAssignOnUserCreation = request.EnableAssignOnUserCreation;
            if (request.AutoAssignCategories != null)
            {
                config.AutoAssignCategories = NormalizeCategories(request.AutoAssignCategories);
            }

            if (request.AssignOnCreationCategories != null)
            {
                config.AssignOnCreationCategories = NormalizeCategories(request.AssignOnCreationCategories);
            }

            if (request.EnableGravatar.HasValue)
            {
                config.EnableGravatar = request.EnableGravatar.Value;
            }

            if (request.EnableImmich.HasValue)
            {
                config.EnableImmich = request.EnableImmich.Value;
            }

            if (request.EnableImmichAlbums.HasValue)
            {
                config.EnableImmichAlbums = request.EnableImmichAlbums.Value;
            }

            if (request.EnableImmichUsers.HasValue)
            {
                config.EnableImmichUsers = request.EnableImmichUsers.Value;
            }

            if (immichUrl != null)
            {
                config.ImmichUrl = immichUrl;
            }

            if (!string.IsNullOrEmpty(request.ImmichApiKey))
            {
                config.ImmichApiKey = request.ImmichApiKey.Trim();
            }

            Plugin.Instance.SaveConfiguration();

            return Ok(new { message = "Settings saved" });
        }

        /// <summary>
        /// Checks the Immich connection. The URL and API key of the request are used when given (so unsaved
        /// credentials can be tested), the saved ones otherwise.
        /// </summary>
        /// <param name="request">The credentials to test.</param>
        /// <returns>The number of albums visible to the key.</returns>
        [HttpPost("ImmichTest")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> TestImmich([FromBody] ImmichTestRequest request)
        {
            if (!Plugin.Config.EnableImmich)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            try
            {
                var albums = await _immichService.ListAlbumsAsync(request.Url, request.ApiKey).ConfigureAwait(false);
                return Ok(new { albumCount = albums.Count });
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "test the Immich connection");
            }
        }

        /// <summary>
        /// Gets the Immich albums available for import.
        /// </summary>
        /// <returns>List of albums.</returns>
        [HttpGet("ImmichAlbums")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> GetImmichAlbums()
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichAlbums)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            try
            {
                var albums = await _immichService.ListAlbumsAsync().ConfigureAwait(false);
                return Ok(albums.Select(a => new { id = a.Id, name = a.Name, assetCount = a.AssetCount }));
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "list the Immich albums");
            }
        }

        /// <summary>
        /// Imports the photos of an Immich album as avatars.
        /// </summary>
        /// <param name="request">The request containing the album ID.</param>
        /// <returns>Import result.</returns>
        [HttpPost("ImportImmichAlbum")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> ImportImmichAlbum([FromBody] ImportImmichAlbumRequest request)
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichAlbums)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            if (string.IsNullOrWhiteSpace(request.AlbumId))
            {
                return BadRequest("No album selected");
            }

            try
            {
                var result = await _immichService.ImportAlbumAsync(request.AlbumId).ConfigureAwait(false);
                return Ok(new
                {
                    albumName = result.AlbumName,
                    totalAssets = result.TotalAssets,
                    importedCount = result.ImportedCount,
                    duplicateCount = result.DuplicateCount,
                    errorCount = result.ErrorCount,
                    skippedCount = result.SkippedCount
                });
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "import the Immich album");
            }
        }

        /// <summary>
        /// Re-imports the Immich albums imported so far, to pick up newly added photos.
        /// </summary>
        /// <returns>Combined import result.</returns>
        [HttpPost("SyncImmichAlbums")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> SyncImmichAlbums()
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichAlbums)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            try
            {
                var result = await _immichService.SyncAlbumsAsync().ConfigureAwait(false);
                return Ok(new
                {
                    albumCount = result.AlbumCount,
                    missingAlbumCount = result.MissingAlbumCount,
                    importedCount = result.ImportedCount,
                    duplicateCount = result.DuplicateCount,
                    errorCount = result.ErrorCount,
                    skippedCount = result.SkippedCount
                });
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "synchronize the Immich albums");
            }
        }

        /// <summary>
        /// Gets the Immich users available for linking.
        /// </summary>
        /// <returns>List of Immich users.</returns>
        [HttpGet("ImmichUsers")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> GetImmichUsers()
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichUsers)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            try
            {
                var users = await _immichService.ListUsersAsync().ConfigureAwait(false);
                return Ok(users.Select(u => new { id = u.Id, name = u.Name, email = u.Email }));
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "list the Immich users");
            }
        }

        /// <summary>
        /// Gets the Jellyfin users with the Immich user each one is linked to.
        /// </summary>
        /// <returns>List of Jellyfin users and their links.</returns>
        [HttpGet("ImmichUserMappings")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult GetImmichUserMappings()
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichUsers)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            var mappings = Plugin.Config.ImmichUserMappings ?? new List<Configuration.ImmichUserMapping>();
            return Ok(GetAllUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new
            {
                userId = u.Id.ToString(),
                username = u.Username,
                immichUserId = mappings.FirstOrDefault(m => m.UserId == u.Id.ToString())?.ImmichUserId ?? string.Empty
            }));
        }

        /// <summary>
        /// Saves the links between Jellyfin users and Immich users. Replaces the whole list.
        /// </summary>
        /// <param name="request">The links.</param>
        /// <returns>Status of operation.</returns>
        [HttpPost("ImmichUserMappings")]
        [Authorize(Policy = "RequiresElevation")]
        public IActionResult SaveImmichUserMappings([FromBody] ImmichUserMappingsRequest request)
        {
            if (Plugin.Instance == null)
            {
                return StatusCode(500, "Plugin not initialized");
            }

            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichUsers)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            var previous = Plugin.Config.ImmichUserMappings ?? new List<Configuration.ImmichUserMapping>();
            var updated = new List<Configuration.ImmichUserMapping>();
            foreach (var item in request.Mappings.Where(m => !string.IsNullOrWhiteSpace(m.ImmichUserId)))
            {
                if (!Guid.TryParse(item.UserId, out var userId))
                {
                    return BadRequest("Invalid user ID format");
                }

                // A link that did not change keeps its last-synced hash, so the user's own avatar choice is not overwritten
                var existing = previous.FirstOrDefault(m => m.UserId == userId.ToString() && m.ImmichUserId == item.ImmichUserId.Trim());
                updated.Add(new Configuration.ImmichUserMapping
                {
                    UserId = userId.ToString(),
                    ImmichUserId = item.ImmichUserId.Trim(),
                    LastSyncedHash = existing?.LastSyncedHash ?? string.Empty
                });
            }

            Plugin.Config.ImmichUserMappings = updated;
            Plugin.Instance.SaveConfiguration();
            return Ok(new { message = "Links saved", linkedCount = updated.Count });
        }

        /// <summary>
        /// Applies the Immich profile pictures of the linked users, when they changed since the last sync.
        /// </summary>
        /// <returns>Combined result.</returns>
        [HttpPost("SyncImmichProfiles")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> SyncImmichProfiles()
        {
            if (!Plugin.Config.EnableImmich || !Plugin.Config.EnableImmichUsers)
            {
                return StatusCode(403, "Immich integration is disabled");
            }

            try
            {
                var result = await _immichService.SyncProfilePicturesAsync().ConfigureAwait(false);
                return Ok(new
                {
                    linkedCount = result.LinkedCount,
                    updatedCount = result.UpdatedCount,
                    unchangedCount = result.UnchangedCount,
                    noPhotoCount = result.NoPhotoCount,
                    errorCount = result.ErrorCount
                });
            }
            catch (Exception ex)
            {
                return ImmichError(ex, "synchronize the Immich profile pictures");
            }
        }

        private static List<string> NormalizeCategories(IEnumerable<string> categories)
        {
            return categories
                .Select(c => (c ?? string.Empty).Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private IActionResult ImmichError(Exception ex, string action)
        {
            switch (ex)
            {
                case InvalidOperationException:
                    return BadRequest(ex.Message);
                case HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized }:
                    return StatusCode(502, "Immich rejected the API key");
                case HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }:
                    return StatusCode(502, "The Immich API key lacks a required permission (albums need album.read, asset.read, asset.view; user profile pictures need user.read, userProfileImage.read)");
                case HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException:
                    // The exception is logged without the request headers, so the API key never reaches the logs
                    _logger.LogWarning(ex, "Failed to {Action}", action);
                    return StatusCode(502, "Could not get a valid answer from Immich");
                default:
                    _logger.LogError(ex, "Failed to {Action}", action);
                    return StatusCode(500, "Unexpected error while contacting Immich");
            }
        }

        /// <summary>
        /// Gets the available online avatar packs from the latest GitHub release.
        /// </summary>
        /// <returns>List of available packs.</returns>
        [HttpGet("OnlinePacks")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> GetOnlinePacks()
        {
            try
            {
                var packs = await _onlinePackService.GetAvailablePacksAsync().ConfigureAwait(false);
                return Ok(packs.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    fileName = p.FileName,
                    downloadUrl = p.DownloadUrl,
                    size = p.Size
                }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get online avatar packs");
                return StatusCode(500, "Failed to retrieve online avatar packs");
            }
        }

        /// <summary>
        /// Imports the selected online avatar packs.
        /// </summary>
        /// <param name="request">The request containing the pack identifiers.</param>
        /// <returns>Import result.</returns>
        [HttpPost("ImportOnlinePacks")]
        [Authorize(Policy = "RequiresElevation")]
        public async Task<IActionResult> ImportOnlinePacks([FromBody] ImportOnlinePacksRequest request)
        {
            try
            {
                if (request.PackIds == null || request.PackIds.Count == 0)
                {
                    return BadRequest("No packs selected");
                }

                var result = await _onlinePackService.ImportPacksAsync(request.PackIds).ConfigureAwait(false);
                return Ok(new
                {
                    importedCount = result.ImportedCount,
                    totalImages = result.TotalImages,
                    duplicateCount = result.DuplicateCount,
                    packResults = result.PackResults.Select(r => new
                    {
                        r.PackId,
                        r.PackName,
                        r.ImportedCount,
                        r.Success,
                        r.ErrorMessage
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to import online avatar packs");
                return StatusCode(500, "Failed to import online avatar packs");
            }
        }

        /// <summary>
        /// Resolves the user targeted by a request and checks that the caller may modify that user.
        /// Users can only modify themselves; administrators can modify anyone.
        /// </summary>
        /// <param name="requestedUserId">The requested user ID, or null for the current user.</param>
        /// <param name="targetUserId">The resolved target user ID.</param>
        /// <returns>An error result, or null when the caller may modify the target user.</returns>
        private IActionResult? ResolveTargetUser(string? requestedUserId, out Guid targetUserId)
        {
            targetUserId = Guid.Empty;

            // Jellyfin stores the authenticated user's ID in the "Jellyfin-UserId" claim (InternalClaimTypes.UserId).
            if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var currentUserId) || currentUserId == Guid.Empty)
            {
                return Unauthorized("User not authenticated");
            }

            if (string.IsNullOrEmpty(requestedUserId))
            {
                targetUserId = currentUserId;
                return null;
            }

            if (!Guid.TryParse(requestedUserId, out targetUserId))
            {
                return BadRequest("Invalid user ID format");
            }

            if (targetUserId != currentUserId && !User.IsInRole("Administrator"))
            {
                return StatusCode(403, "Only administrators can modify other users' avatars");
            }

            return null;
        }

        /// <summary>
        /// Gets all users, compatible with both Jellyfin ≤10.11.8 (Users property)
        /// and Jellyfin ≥10.11.9 (GetUsers() method).
        /// See the changelog for release 10.11.9: https://github.com/jellyfin/jellyfin/compare/v10.11.8...v10.11.9.
        /// </summary>
        private IEnumerable<Jellyfin.Database.Implementations.Entities.User> GetAllUsers()
        {
            var managerObj = (object)_userManager;
            var getUsersMethod = managerObj.GetType().GetMethod("GetUsers", Type.EmptyTypes);
            if (getUsersMethod != null)
            {
                return (IEnumerable<Jellyfin.Database.Implementations.Entities.User>)(getUsersMethod.Invoke(_userManager, null) ?? Enumerable.Empty<Jellyfin.Database.Implementations.Entities.User>());
            }

            var usersProperty = managerObj.GetType().GetProperty("Users");
            if (usersProperty != null)
            {
                return (IEnumerable<Jellyfin.Database.Implementations.Entities.User>)(usersProperty.GetValue(_userManager) ?? Enumerable.Empty<Jellyfin.Database.Implementations.Entities.User>());
            }

            _logger.LogWarning("Could not find Users property or GetUsers() method on IUserManager");
            return Enumerable.Empty<Jellyfin.Database.Implementations.Entities.User>();
        }
    }
}
