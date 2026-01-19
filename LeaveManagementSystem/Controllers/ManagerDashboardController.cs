using LeaveManagementSystem.Models;
using LeaveManagementSystem.Models.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace LeaveManagementSystem.Controllers
{
    [Authorize(Roles = "Manager")]
    public class ManagerDashboardController : Controller
    {
        private readonly DatabaseContext _context;

        public ManagerDashboardController(DatabaseContext context)
        {
            _context = context;
        }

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
                // Token invalid - delete cookie
                Response.Cookies.Delete("jwt_token");
            }

            return 0;
        }

        private bool GetRoleFromJwt()
        {
            var jwtToken = HttpContext.Request.Cookies["jwt_token"];
            if (string.IsNullOrEmpty(jwtToken))
                return false;

            try
            {
                var handler = new JwtSecurityTokenHandler();
                var token = handler.ReadJwtToken(jwtToken);
                var role = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value; return role == "Manager";
            }
            catch
            {
                Response.Cookies.Delete("jwt_token");
                return false;
            }
        }
        // GET: Manager Dashboard
        public async Task<IActionResult> Index()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            // Dashboard metrics jo boxes mei data show krega jab manager dashboarb pr ata
            ViewBag.PendingRequests = await _context.LeaveApplications
                .CountAsync(l => l.User.ManagerId == managerId && l.Status == "Pending");
            ViewBag.TeamMembers = await _context.Users
                .CountAsync(u => u.ManagerId == managerId && u.IsActive);
            ViewBag.ApprovedThisMonth = await _context.LeaveApplications
                .CountAsync(l => l.User.ManagerId == managerId &&
                                l.Status == "Approved" &&
                                l.ActionDate.HasValue &&
                                l.ActionDate.Value.Month == DateTime.Now.Month);
            ViewBag.TotalTeamLeaves = await _context.LeaveApplications
                .CountAsync(l => l.User.ManagerId == managerId);

            
            ViewBag.MyPendingLeaves = await _context.LeaveApplications
                .CountAsync(l => l.UserId == managerId && l.Status == "Pending");
            ViewBag.MyApprovedLeaves = await _context.LeaveApplications
                .CountAsync(l => l.UserId == managerId && l.Status == "Approved");

            var recentRequests = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType)
                .Where(l => l.User.ManagerId == managerId && l.Status == "Pending")
                .OrderByDescending(l => l.AppliedOn)
                .Take(5)
                .ToListAsync();
            ViewBag.RecentRequests = recentRequests;

           
            var myRecentLeaves = await _context.LeaveApplications
                .Include(l => l.LeaveType)
                .Where(l => l.UserId == managerId)
                .OrderByDescending(l => l.AppliedOn)
                .Take(5)
                .ToListAsync();
            ViewBag.MyRecentLeaves = myRecentLeaves;

            // manager ki leave ke remaining balances
            var balances = await _context.LeaveBalances
                .Include(b => b.LeaveType)
                .Where(b => b.UserId == managerId)
                .ToListAsync();
            ViewBag.LeaveBalances = balances;

            return View("Manager");
        }

        // GET: Apply for Leave (Manager's own leave)
        public async Task<IActionResult> ApplyLeave()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            // manager ke leave balance ko check krareinge
            var hasBalances = await _context.LeaveBalances
                .AnyAsync(b => b.UserId == managerId);

            if (!hasBalances)
            {
                await CreateDefaultLeaveBalancesForUser(managerId);
                TempData["InfoMessage"] = "Leave balances created automatically.";
            }

            var leaveTypes = await _context.LeaveTypes.ToListAsync();
            ViewBag.LeaveTypes = new SelectList(leaveTypes, "LeaveTypeId", "Name");  //leaves kis type ki ha ye dropdown se ayega

            var balances = await _context.LeaveBalances
                .Include(b => b.LeaveType)
                .Where(b => b.UserId == managerId)
                .ToListAsync();

            ViewBag.LeaveBalances = balances;
            return View();
        }

        
        private async Task CreateDefaultLeaveBalancesForUser(int userId)
        {
            try
            {
                var leaveTypes = await _context.LeaveTypes.ToListAsync();
                foreach (var leaveType in leaveTypes)
                {
                    // Check if balance already exists
                    var existingBalance = await _context.LeaveBalances 
                        .FirstOrDefaultAsync(b => b.UserId == userId && b.LeaveTypeId == leaveType.LeaveTypeId);

                    if (existingBalance == null)
                    {
                        var leaveBalance = new LeaveBalance
                        {
                            UserId = userId,
                            LeaveTypeId = leaveType.LeaveTypeId,
                            TotalAssigned = leaveType.MaxPerYear,
                            Used = 0,
                            Remaining = leaveType.MaxPerYear
                        };
                        _context.LeaveBalances.Add(leaveBalance);
                    }
                }
                await _context.SaveChangesAsync(); 
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error creating leave balances: {ex.Message}");
            }
        }

        // ✅ POST: Apply for Leave (Manager's own leave)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyLeave(LeaveApplication model)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var manager = await _context.Users //await ka matlab: server is query ke complete hone tak wait karega, par thread free hai.
                .Include(u => u.Department)
                .FirstOrDefaultAsync(u => u.UserId == managerId);

            if (manager == null)
            {
                TempData["ErrorMessage"] = "Manager not found.";
                return RedirectToAction("Index");
            }

            
            if (model.LeaveTypeId <= 0)
            {
                TempData["ErrorMessage"] = "Please select a leave type";
                return await LoadManagerApplyLeavePage(managerId);
            }

            if (model.StartDate == default || model.EndDate == default)
            {
                TempData["ErrorMessage"] = "Please select both start and end dates";
                return await LoadManagerApplyLeavePage(managerId);
            }

            if (string.IsNullOrWhiteSpace(model.Reason) || model.Reason.Length < 10)
            {
                TempData["ErrorMessage"] = "Reason must be at least 10 characters";
                return await LoadManagerApplyLeavePage(managerId);
            }

            if (model.EndDate < model.StartDate)
            {
                TempData["ErrorMessage"] = "End date cannot be earlier than start date";
                return await LoadManagerApplyLeavePage(managerId);
            }

            try
            {
                
                model.TotalDays = (model.EndDate - model.StartDate).Days + 1;
                model.UserId = managerId;
                model.Status = "Pending"; 
                model.AppliedOn = DateTime.Now;

                // hum log manager ka leave balance check krte lekin abhi jo hai balance deduct nhiu hota kyunke approval scene nhi aya ab tk
                var balance = await _context.LeaveBalances
                    .FirstOrDefaultAsync(b => b.UserId == managerId && b.LeaveTypeId == model.LeaveTypeId);

                if (balance == null)
                {
                    var leaveType = await _context.LeaveTypes.FindAsync(model.LeaveTypeId);
                    if (leaveType != null)
                    {
                       
                        balance = new LeaveBalance
                        {
                            UserId = managerId,
                            LeaveTypeId = model.LeaveTypeId,
                            TotalAssigned = leaveType.MaxPerYear,
                            Used = 0,
                            Remaining = leaveType.MaxPerYear
                        };
                        _context.LeaveBalances.Add(balance);
                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        TempData["ErrorMessage"] = "Leave type not found";
                        return await LoadManagerApplyLeavePage(managerId);
                    }
                }

                
                if (model.TotalDays > balance.Remaining)
                {
                    TempData["ErrorMessage"] = $"Not enough leave balance. Available: {balance.Remaining} days";
                    return await LoadManagerApplyLeavePage(managerId);
                }

                // Check ke same period ki leave tou nhi mange
                var overlappingLeaves = await _context.LeaveApplications
                    .Where(l => l.UserId == managerId &&
                               l.Status != "Rejected" &&
                               l.Status != "Cancelled" &&
                               ((model.StartDate >= l.StartDate && model.StartDate <= l.EndDate) ||
                                (model.EndDate >= l.StartDate && model.EndDate <= l.EndDate) ||
                                (l.StartDate >= model.StartDate && l.StartDate <= model.EndDate)))
                    .ToListAsync();

                if (overlappingLeaves.Any())
                {
                    TempData["ErrorMessage"] = "You have already applied for leave during this period.";
                    return await LoadManagerApplyLeavePage(managerId);
                }

                
                _context.LeaveApplications.Add(model);
                await _context.SaveChangesAsync();

                // Create notification for all active Adminsince Manager leaves are approved by Admin
                var admins = await _context.Users
                    .Where(u => u.Role == "Admin" && u.IsActive)
                    .ToListAsync();

                foreach (var admin in admins)
                {
                    var leaveType = await _context.LeaveTypes.FindAsync(model.LeaveTypeId);
                    var notification = new Notification
                    {
                        UserId = admin.UserId,
                        Message = $"{manager.FullName} (Manager) has applied for {model.TotalDays} day(s) of {leaveType?.Name ?? "leave"} from {model.StartDate:dd-MMM-yyyy} to {model.EndDate:dd-MMM-yyyy}. Department: {manager.Department?.Name ?? "N/A"}",
                        CreatedOn = DateTime.Now
                    };
                    _context.Notifications.Add(notification);
                }
                await _context.SaveChangesAsync();

                //manager ko notify krte for confirmation
                try
                {
                    if (!string.IsNullOrEmpty(manager.Email))
                    {
                        Email.SendManagerApplied(manager.Email, manager.FullName, model);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Email error: {ex.Message}");
                }

                TempData["SuccessMessage"] = "Leave application submitted successfully! It will be reviewed by Admin.";
                return RedirectToAction("Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error: {ex.Message}";
                return await LoadManagerApplyLeavePage(managerId);
            }
        }

        
        private async Task<IActionResult> LoadManagerApplyLeavePage(int managerId)
        {
            var leaveTypes = await _context.LeaveTypes.ToListAsync();
            ViewBag.LeaveTypes = new SelectList(leaveTypes, "LeaveTypeId", "Name");//for dropdowm of leave type

            var balances = await _context.LeaveBalances
                .Include(b => b.LeaveType)
                .Where(b => b.UserId == managerId)
                .ToListAsync();

            ViewBag.LeaveBalances = balances;
            return View("ApplyLeave");
        }

       
        public async Task<IActionResult> MyLeaves()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var leaves = await _context.LeaveApplications
                .Include(l => l.LeaveType)
                .Where(l => l.UserId == managerId)
                .OrderByDescending(l => l.AppliedOn)
                .ToListAsync();

            return View(leaves);
        }

        
        public async Task<IActionResult> CancelLeave(int id)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var leave = await _context.LeaveApplications
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.UserId == managerId);

            if (leave == null)
            {
                TempData["ErrorMessage"] = "Leave application not found.";
                return RedirectToAction("MyLeaves");
            }

            if (leave.Status != "Pending")
            {
                TempData["ErrorMessage"] = $"Cannot cancel leave with status: {leave.Status}";
                return RedirectToAction("MyLeaves");
            }

            try
            {
                leave.Status = "Cancelled";
                leave.ActionDate = DateTime.Now;
                leave.ManagerComments = "-";

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "Leave application cancelled successfully.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error cancelling leave: {ex.Message}";
            }

            return RedirectToAction("MyLeaves");
        }

        // Team ke members ki pending request ki list
        public async Task<IActionResult> PendingRequests()
        {
            int managerId = GetUserIdFromJwt(); 
            if (managerId == 0 || !GetRoleFromJwt())

                return RedirectToAction("Index", "Home");

            var pendingRequests = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.LeaveType)
                .Where(l => l.User.ManagerId == managerId && l.Status == "Pending")
                .OrderByDescending(l => l.AppliedOn)
                .ToListAsync();

            return View(pendingRequests);
        }

        // jab manager jo hai team ki leaverquest ki details dekhne hou
        public async Task<IActionResult> ViewRequest(int? id, int? userId)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            LeaveApplication leaveRequest = null; //Is variable mein baad mein database se leave load hogi.

            // If specific leave ID provided tou check ke id match hai aur employe ka manager kaun
            if (id.HasValue)
            {
                leaveRequest = await _context.LeaveApplications
                    .Include(l => l.User)
                      .ThenInclude(u => u.Department)
                    .Include(l => l.User)
                      .ThenInclude(u => u.Manager)
                    .Include(l => l.LeaveType)
                    .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.ManagerId == managerId);
            }
            // If user ID provided, check ke ye employee user ke under hai
            else if (userId.HasValue)
            {
               
                var employee = await _context.Users
                    .FirstOrDefaultAsync(u => u.UserId == userId && u.ManagerId == managerId);

                if (employee == null)
                {
                    TempData["ErrorMessage"] = "Employee not found or not under your management.";
                    return RedirectToAction("TeamMembers");
                }

                
                leaveRequest = await _context.LeaveApplications
                    .Include(l => l.User)
                    .Include(l => l.LeaveType)
                    .Where(l => l.UserId == userId && l.Status == "Pending")
                    .OrderByDescending(l => l.AppliedOn)
                    .FirstOrDefaultAsync();

                if (leaveRequest == null)
                {
                    TempData["InfoMessage"] = "No pending leave requests found for this employee.";
                    return RedirectToAction("EmployeeLeaveHistory", new { employeeId = userId });
                }
            }

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Leave request not found or you don't have permission.";
                return RedirectToAction("PendingRequests");
            }

           
            var leaveBalance = await _context.LeaveBalances
                .FirstOrDefaultAsync(lb => lb.UserId == leaveRequest.UserId &&
                                         lb.LeaveTypeId == leaveRequest.LeaveTypeId);

            ViewBag.LeaveBalance = leaveBalance;
            ViewBag.AvailableBalance = leaveBalance?.Remaining ?? 0; //total and remaining balance view mei show hoga

            return View(leaveRequest);
        }

        // POST: Approve Request - Only deduct balance when approving
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveRequest(int id, string comments)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.ManagerId == managerId);

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Leave request not found.";
                return RedirectToAction("PendingRequests");
            }

            if (leaveRequest.Status != "Pending")
            {
                TempData["ErrorMessage"] = $"Leave request is already {leaveRequest.Status.ToLower()}.";
                return RedirectToAction("ViewRequest", new { id });
            }

            try
            {
                // Check leave balance at approval time
                var leaveBalance = await _context.LeaveBalances
                    .FirstOrDefaultAsync(lb => lb.UserId == leaveRequest.UserId &&
                                             lb.LeaveTypeId == leaveRequest.LeaveTypeId);

                if (leaveBalance == null)
                {
                    TempData["ErrorMessage"] = "Leave balance not found for employee.";
                    return RedirectToAction("ViewRequest", new { id });
                }

                
                if (leaveRequest.TotalDays > leaveBalance.Remaining)
                {
                    TempData["ErrorMessage"] = $"Cannot approve. Employee has only {leaveBalance.Remaining} days remaining (requested: {leaveRequest.TotalDays} days).";
                    return RedirectToAction("ViewRequest", new { id });
                }

                leaveRequest.Status = "Approved";
                leaveRequest.ManagerComments = comments;
                leaveRequest.ActionDate = DateTime.Now;

                
                leaveBalance.Used += leaveRequest.TotalDays;
                leaveBalance.Remaining = leaveBalance.TotalAssigned - leaveBalance.Used;

                
                var notification = new Notification
                {
                    UserId = leaveRequest.UserId,
                    Message = $"Your leave request ({leaveRequest.LeaveType.Name}) from {leaveRequest.StartDate:dd-MMM-yyyy} to {leaveRequest.EndDate:dd-MMM-yyyy} has been APPROVED by your manager." +
                              (string.IsNullOrEmpty(comments) ? "" : $" Comments: {comments}"),
                    CreatedOn = DateTime.Now
                };
                _context.Notifications.Add(notification);

                await _context.SaveChangesAsync();

                try
                {
                    var employee = await _context.Users.FindAsync(leaveRequest.UserId);
                    var manager = await _context.Users.FindAsync(managerId);

                    if (employee != null && manager != null && !string.IsNullOrEmpty(employee.Email))
                    {
                        Email.SendEmployeeStatus(employee.Email, employee.FullName, leaveRequest, manager.FullName);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Email error: {ex.Message}");
                }
                TempData["SuccessMessage"] = $"Leave request approved successfully for {leaveRequest.User.FullName}. Balance deducted: {leaveRequest.TotalDays} days.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error approving leave request: {ex.Message}";
            }

            return RedirectToAction("PendingRequests");
        }

        // POST: Reject Request 
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectRequest(int id, string comments)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            
            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType) 
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.ManagerId == managerId);

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Leave request not found.";
                return RedirectToAction("PendingRequests");
            }

            if (leaveRequest.Status != "Pending")
            {
                TempData["ErrorMessage"] = $"Leave request is already {leaveRequest.Status.ToLower()}.";
                return RedirectToAction("PendingRequests");
            }

            try
            {
                
                leaveRequest.Status = "Rejected";
                leaveRequest.ManagerComments = comments;
                leaveRequest.ActionDate = DateTime.Now;

                //Check if LeaveType is null before accessing Name property
                string leaveTypeName = leaveRequest.LeaveType?.Name ?? "leave";

              
                var notification = new Notification
                {
                    UserId = leaveRequest.UserId,
                    Message = $"Your {leaveTypeName} request from {leaveRequest.StartDate:dd-MMM-yyyy} to {leaveRequest.EndDate:dd-MMM-yyyy} has been REJECTED by your manager." +
                              (string.IsNullOrEmpty(comments) ? "" : $" Comments: {comments}"),
                    CreatedOn = DateTime.Now
                };
                _context.Notifications.Add(notification);

                await _context.SaveChangesAsync();
                try
                {
                    var employee = await _context.Users.FindAsync(leaveRequest.UserId);
                    var manager = await _context.Users.FindAsync(managerId);

                    if (employee != null && manager != null && !string.IsNullOrEmpty(employee.Email))
                    {
                        Email.SendEmployeeStatus(employee.Email, employee.FullName, leaveRequest, manager.FullName);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Email error: {ex.Message}");
                }

                TempData["SuccessMessage"] = $"Leave request rejected for {leaveRequest.User.FullName}. No balance deducted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error rejecting leave request: {ex.Message}";
            }

            return RedirectToAction("PendingRequests");
        }

        // ✅ GET: Team Members List
        public async Task<IActionResult> TeamMembers()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var teamMembers = await _context.Users
                .Include(u => u.Department)
                .Where(u => u.ManagerId == managerId && u.IsActive)
                .OrderBy(u => u.FullName)
                .ToListAsync();

           
            var teamMemberDetails = new List<TeamMemberDetail>(); //khaali list banaye jismei hum user + user ki leeeavebalance aur pending leaves

            foreach (var member in teamMembers)
            {   //saare leavetypes aur unaka count ajayega
                var leaveBalances = await _context.LeaveBalances
                    .Include(lb => lb.LeaveType)
                    .Where(lb => lb.UserId == member.UserId)
                    .ToListAsync();

                var pendingRequests = await _context.LeaveApplications
                    .CountAsync(l => l.UserId == member.UserId && l.Status == "Pending");

                teamMemberDetails.Add(new TeamMemberDetail
                {
                    User = member,
                    LeaveBalances = leaveBalances,
                    PendingRequests = pendingRequests
                });
            }

            ViewBag.TeamMemberDetails = teamMemberDetails;
            return View(teamMembers);
        }

        // Helper class for TeamMembers view
        public class TeamMemberDetail
        {
            public User User { get; set; } = null!;
            public List<LeaveBalance> LeaveBalances { get; set; } = new List<LeaveBalance>();
            public int PendingRequests { get; set; }
        }

        // GET: Team Leave Calendar
        public async Task<IActionResult> TeamCalendar()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            return View();
        }

        // GET: Get Team Leave Events (AJAX for calendar)
        public async Task<JsonResult> GetTeamLeaveEvents()
        {
            var managerId = GetUserIdFromJwt();
            if (managerId == 0) return Json(new { success = false, message = "Not authenticated" });

            try
            {
                // Get all leaves for team members (not just approved)
                var teamLeaves = await _context.LeaveApplications
                    .Include(l => l.User)
                    .Include(l => l.LeaveType)
                    .Where(l => l.User.ManagerId == managerId)
                    .Select(l => new
                    {
                        id = l.LeaveId,
                        title = $"{l.User.FullName} - {l.LeaveType.Name}",
                        start = l.StartDate.ToString("yyyy-MM-dd"),
                        end = l.EndDate.AddDays(1).ToString("yyyy-MM-dd"), 
                        color = l.Status == "Approved" ? "#22c55e" :
                               l.Status == "Pending" ? "#f59e0b" : "#ef4444",
                        employee = l.User.FullName,
                        leaveType = l.LeaveType.Name,
                        days = l.TotalDays,
                        status = l.Status,
                        reason = l.Reason,
                        appliedOn = l.AppliedOn.ToString("yyyy-MM-dd")
                    })
                    .ToListAsync();

                return Json(new { success = true, events = teamLeaves });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // GET: Team Leave Reports
        public async Task<IActionResult> TeamReports()
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0 || !GetRoleFromJwt())
                return RedirectToAction("Index", "Home");

            var currentYear = DateTime.Now.Year;

            
            var monthlyLeaves = await _context.LeaveApplications
                .Include(l => l.User)
                .Where(l => l.User.ManagerId == managerId &&
                           l.StartDate.Year == currentYear)
                .GroupBy(l => l.StartDate.Month)
                .Select(g => new
                {
                    Month = g.Key,
                    Count = g.Count(),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected")
                })
                .OrderBy(g => g.Month)
                .ToListAsync();

            ViewBag.MonthlyLeaves = monthlyLeaves;

            // Leave type distribution
            var leaveTypeStats = await _context.LeaveApplications
                .Include(l => l.LeaveType)
                .Where(l => l.User.ManagerId == managerId &&
                           l.StartDate.Year == currentYear)
                .GroupBy(l => l.LeaveType.Name)
                .Select(g => new
                {
                    LeaveType = g.Key,
                    Count = g.Count(),
                    TotalDays = g.Sum(x => x.TotalDays)
                })
                .ToListAsync();

            ViewBag.LeaveTypeStats = leaveTypeStats;

            // Employee-wise leave summary
            var employeeStats = await _context.LeaveApplications
                .Include(l => l.User)
                .Where(l => l.User.ManagerId == managerId &&
                           l.StartDate.Year == currentYear)
                .GroupBy(l => new { l.UserId, l.User.FullName })
                .Select(g => new
                {
                    EmployeeName = g.Key.FullName,
                    TotalLeaves = g.Count(),
                    TotalDays = g.Sum(x => x.TotalDays),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected")
                })
                .OrderByDescending(g => g.TotalDays)
                .ToListAsync();

            ViewBag.EmployeeStats = employeeStats;

            return View();
        }


        // GET: Mark Notification as Read
        public async Task<IActionResult> MarkNotificationAsRead(int id)
        {
            int managerId = GetUserIdFromJwt();
            if (managerId == 0)
                return Json(new { success = false, message = "Not authenticated" });

            var notification = await _context.Notifications
                .FirstOrDefaultAsync(n => n.NotificationId == id && n.UserId == managerId);

            if (notification != null)
            {
                notification.IsRead = true;
                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }

            return Json(new { success = false });
        }
        
    }
}