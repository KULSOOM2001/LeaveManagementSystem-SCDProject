using LeaveManagementSystem.Models;
using LeaveManagementSystem.Models.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace LeaveManagementSystem.Controllers
{
    [Authorize(Roles = "Employee")]
    public class EmployeeDashboardController : Controller
    {
        private readonly DatabaseContext _context;

        public EmployeeDashboardController(DatabaseContext context)
        {
            _context = context;
        }

        // ✅ Helper: Get current user ID from JWT
        private int GetUserIdFromJwt()
        {
            var jwtToken = HttpContext.Request.Cookies["jwt_token"];
            if (string.IsNullOrEmpty(jwtToken))
                return 0;

            try
            {
                var handler = new JwtSecurityTokenHandler();
                var token = handler.ReadJwtToken(jwtToken);
                var userIdClaim = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier)?.Value;
                if (int.TryParse(userIdClaim, out int userId))
                    return userId;
            }
            catch
            {
                Response.Cookies.Delete("jwt_token");
            }

            return 0;
        }

        // ✅ Helper: Check if current user is Employee
        private bool IsEmployee()
        {
            var jwtToken = HttpContext.Request.Cookies["jwt_token"];
            if (string.IsNullOrEmpty(jwtToken))
                return false;

            try
            {
                var handler = new JwtSecurityTokenHandler();
                var token = handler.ReadJwtToken(jwtToken);
                var role = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value;
                return role == "Employee";
            }
            catch
            {
                Response.Cookies.Delete("jwt_token");
                return false;
            }
        }

        // GET: Employee Dashboard
        public async Task<IActionResult> Index()
        {
            int userId = GetUserIdFromJwt();
            if (userId == 0 || !IsEmployee())
            {
                TempData["Error"] = "Please login to continue";
                return RedirectToAction("Index", "Home");
            }

            ViewBag.MyLeaves = await _context.LeaveApplications.CountAsync(x => x.UserId == userId);
            ViewBag.PendingLeaves = await _context.LeaveApplications.CountAsync(x => x.UserId == userId && x.Status == "Pending");
            ViewBag.ApprovedLeaves = await _context.LeaveApplications.CountAsync(x => x.UserId == userId && x.Status == "Approved");

            var recentLeaves = await _context.LeaveApplications
                .Include(l => l.LeaveType)
                .Where(x => x.UserId == userId)
                .OrderByDescending(x => x.AppliedOn)
                .Take(5)
                .ToListAsync();
            ViewBag.RecentLeaves = recentLeaves;

            var balances = await _context.LeaveBalances
                .Include(b => b.LeaveType)
                .Where(b => b.UserId == userId)
                .ToListAsync();
            ViewBag.LeaveBalances = balances;

            return View("Employee");
        }

        // GET: Apply Leave
        public async Task<IActionResult> ApplyLeave()
        {
            int userId = GetUserIdFromJwt();
            if (userId == 0 || !IsEmployee())
            {
                TempData["Error"] = "Please login to continue";
                return RedirectToAction("Index", "Home");
            }

           
            var hasBalances = await _context.LeaveBalances.AnyAsync(b => b.UserId == userId);
            if (!hasBalances)
            {
                var leaveTypes = await _context.LeaveTypes.ToListAsync();
                foreach (var lt in leaveTypes)
                {
                    _context.LeaveBalances.Add(new LeaveBalance
                    {
                        UserId = userId,
                        LeaveTypeId = lt.LeaveTypeId,
                        TotalAssigned = lt.MaxPerYear,
                        Used = 0,
                        Remaining = lt.MaxPerYear
                    });
                }
                await _context.SaveChangesAsync();
            }

            ViewBag.LeaveTypes = new SelectList(await _context.LeaveTypes.ToListAsync(), "LeaveTypeId", "Name");
            ViewBag.LeaveBalances = await _context.LeaveBalances
                .Include(b => b.LeaveType)
                .Where(b => b.UserId == userId)
                .ToListAsync();

            return View();
        }

        // POST: Apply Leave
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyLeave(LeaveApplication model)
        {
            int userId = GetUserIdFromJwt();
            if (userId == 0 || !IsEmployee())
            {
                TempData["Error"] = "Please login to continue";
                return RedirectToAction("Index", "Home");
            }

            var user = await _context.Users.Include(u => u.Manager).FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null)
            {
                TempData["ErrorMessage"] = "User not found.";
                return RedirectToAction("Index");
            }

            // Manual validations
            if (model.LeaveTypeId <= 0 || model.StartDate == default || model.EndDate == default || string.IsNullOrWhiteSpace(model.Reason) || model.Reason.Length < 10 || model.EndDate < model.StartDate)
            {
                TempData["ErrorMessage"] = "Please check your leave input.";
                return await LoadApplyLeavePage(userId);
            }

            try
            {
                model.TotalDays = (model.EndDate - model.StartDate).Days + 1;
                model.UserId = userId;
                model.Status = "Pending";
                model.AppliedOn = DateTime.Now;

                // Check balance
                var balance = await _context.LeaveBalances.FirstOrDefaultAsync(b => b.UserId == userId && b.LeaveTypeId == model.LeaveTypeId);
                if (balance == null)
                {
                    var lt = await _context.LeaveTypes.FindAsync(model.LeaveTypeId);
                    if (lt != null)
                    {
                        balance = new LeaveBalance
                        {
                            UserId = userId,
                            LeaveTypeId = lt.LeaveTypeId,
                            TotalAssigned = lt.MaxPerYear,
                            Used = 0,
                            Remaining = lt.MaxPerYear
                        };
                        _context.LeaveBalances.Add(balance);
                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        TempData["ErrorMessage"] = "Leave type not found";
                        return await LoadApplyLeavePage(userId);
                    }
                }

                if (model.TotalDays > balance.Remaining)
                {
                    TempData["ErrorMessage"] = $"Not enough leave balance ({balance.Remaining} days).";
                    return await LoadApplyLeavePage(userId);
                }

                // Overlapping leaves
                var overlapping = await _context.LeaveApplications
                    .Where(l => l.UserId == userId && l.Status != "Rejected" && l.Status != "Cancelled" &&
                        ((model.StartDate >= l.StartDate && model.StartDate <= l.EndDate) ||
                         (model.EndDate >= l.StartDate && model.EndDate <= l.EndDate) ||
                         (l.StartDate >= model.StartDate && l.StartDate <= model.EndDate)))
                    .ToListAsync();

                if (overlapping.Any())
                {
                    TempData["ErrorMessage"] = "You have already applied for leave during this period.";
                    return await LoadApplyLeavePage(userId);
                }

                _context.LeaveApplications.Add(model);
                await _context.SaveChangesAsync();

               
                if (user.ManagerId != null)
                {
                    var lt = await _context.LeaveTypes.FindAsync(model.LeaveTypeId);
                    _context.Notifications.Add(new Notification
                    {
                        UserId = user.ManagerId.Value,
                        Message = $"{user.FullName} has applied for {model.TotalDays} day(s) of {lt?.Name ?? "leave"} from {model.StartDate:dd-MMM-yyyy} to {model.EndDate:dd-MMM-yyyy}.",
                        CreatedOn = DateTime.Now
                    });
                    await _context.SaveChangesAsync();
                }

                TempData["SuccessMessage"] = "Leave application submitted successfully!";
                return RedirectToAction("Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error: {ex.Message}";
                return await LoadApplyLeavePage(userId);
            }
        }

        // Reload ApplyLeave page
        private async Task<IActionResult> LoadApplyLeavePage(int userId)
        {
            ViewBag.LeaveTypes = new SelectList(await _context.LeaveTypes.ToListAsync(), "LeaveTypeId", "Name");
            ViewBag.LeaveBalances = await _context.LeaveBalances.Include(b => b.LeaveType).Where(b => b.UserId == userId).ToListAsync();
            return View("ApplyLeave");
        }

        // My Leaves
        public async Task<IActionResult> MyLeaves()
        {
            int userId = GetUserIdFromJwt();
            if (userId == 0 || !IsEmployee()) return RedirectToAction("Index", "Home");

            var leaves = await _context.LeaveApplications.Include(l => l.LeaveType).Where(l => l.UserId == userId).OrderByDescending(l => l.AppliedOn).ToListAsync();
            return View(leaves);
        }

        // Cancel Leave
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelLeave(int id)
        {
            int userId = GetUserIdFromJwt();
            if (userId == 0 || !IsEmployee()) return RedirectToAction("Index", "Home");

            var leave = await _context.LeaveApplications.FirstOrDefaultAsync(l => l.LeaveId == id && l.UserId == userId);
            if (leave == null) { TempData["ErrorMessage"] = "Leave not found"; return RedirectToAction("MyLeaves"); }
            if (leave.Status != "Pending") { TempData["ErrorMessage"] = "Cannot cancel leave"; return RedirectToAction("MyLeaves"); }

            leave.Status = "Cancelled";
            leave.ActionDate = null;
            leave.ManagerComments = null;
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Leave cancelled successfully.";
            return RedirectToAction("MyLeaves");
        }
    }
}
