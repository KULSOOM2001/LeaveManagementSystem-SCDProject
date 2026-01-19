using LeaveManagementSystem.Models;
using LeaveManagementSystem.Models.Entities;
using LeaveManagementSystem.Models.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;


namespace LeaveManagementSystem.Controllers
{
    [Authorize(Roles = "Admin")] 
    public class DashboardController : Controller
    {
        private readonly DatabaseContext _context;

        public DashboardController(DatabaseContext context)
        {
            _context = context;
        }
        private bool IsAdmin()
        {
            var jwtToken = HttpContext.Request.Cookies["jwt_token"];
            if (string.IsNullOrEmpty(jwtToken)) return false;

            try
            {
                var handler = new JwtSecurityTokenHandler();
                var token = handler.ReadJwtToken(jwtToken);
                var role = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value;
                return role == "Admin";
            }
            catch
            {
                Response.Cookies.Delete("jwt_token");
                return false;
            }
        }
        private int GetUserIdFromJwt()
        {
            var jwtToken = HttpContext.Request.Cookies["jwt_token"];
            if (string.IsNullOrEmpty(jwtToken)) return 0;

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
        // ---------------------------
        // Admin Dashboard
        // ---------------------------
        public async Task<IActionResult> Admin()
        {
           
            if (!IsAdmin()) 
                return RedirectToAction("Index", "Home");


            ViewBag.TotalUsers = await _context.Users.CountAsync();
            ViewBag.TotalEmployees = await _context.Users.CountAsync(u => u.Role == "Employee");
            ViewBag.TotalManagers = await _context.Users.CountAsync(u => u.Role == "Manager");
            ViewBag.TotalLeaveRequests = await _context.LeaveApplications.CountAsync();
            ViewBag.TotalLeaveTypes = await _context.LeaveTypes.CountAsync();
            ViewBag.TotalDepartments = await _context.Departments.CountAsync();
            ViewBag.PendingApprovals = await _context.LeaveApplications.CountAsync(l => l.Status == "Pending");


            ViewBag.PendingManagerLeaves = await _context.LeaveApplications
                .CountAsync(l => l.Status == "Pending" && l.User.Role == "Manager");

            ViewBag.ApprovedThisMonth = await _context.LeaveApplications
                .CountAsync(l => l.Status == "Approved" &&
                               l.StartDate.Month == DateTime.Now.Month &&
                               l.StartDate.Year == DateTime.Now.Year);

            ViewBag.ThisMonthLeaves = await _context.LeaveApplications
                .CountAsync(l => l.StartDate.Month == DateTime.Now.Month &&
                               l.StartDate.Year == DateTime.Now.Year);

            var usersList = await _context.Users
                .AsNoTracking()
                .Include(u => u.Manager)
                .Include(u => u.Department)
                .OrderBy(u => u.UserId)
                .ToListAsync();

            ViewBag.Users = usersList;
            ViewBag.Departments = await _context.Departments.AsNoTracking().ToListAsync();


            var allLeaves = await _context.LeaveApplications
                .AsNoTracking()
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.LeaveType)
                .OrderByDescending(l => l.AppliedOn)
                .ToListAsync();

            ViewBag.Leaves = allLeaves;


            var managerLeaves = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.LeaveType)
                .Where(l => l.Status == "Pending" && l.User.Role == "Manager")
                .OrderByDescending(l => l.AppliedOn)
                .Take(5)
                .ToListAsync();

            ViewBag.ManagerLeaves = managerLeaves;

            return View();
        }

        // ---------------------------
        // ✅ GET: Manager Leave Requests (for Admin approval) - UPDATED
        // ---------------------------
        public async Task<IActionResult> ManagerLeaveRequests()
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var managerLeaves = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.LeaveType)
                .Where(l => l.Status == "Pending" && l.User.Role == "Manager")
                .OrderByDescending(l => l.AppliedOn)
                .ToListAsync();

            return View(managerLeaves);
        }

        // ---------------------------
        // ✅ GET: View Manager Leave Request Details
        // ---------------------------
        public async Task<IActionResult> ViewManagerLeaveRequest(int id)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.Role == "Manager");

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Manager leave request not found.";
                return RedirectToAction("ManagerLeaveRequests");
            }

            var leaveBalance = await _context.LeaveBalances
                .FirstOrDefaultAsync(lb => lb.UserId == leaveRequest.UserId &&
                                         lb.LeaveTypeId == leaveRequest.LeaveTypeId);

            ViewBag.LeaveBalance = leaveBalance;
            ViewBag.AvailableBalance = leaveBalance?.Remaining ?? 0;

            return View(leaveRequest);
        }

        // ---------------------------
        // ✅ POST: Approve Manager Leave Request
        // ---------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveManagerLeave(int id, string comments)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.Role == "Manager");

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Manager leave request not found.";
                return RedirectToAction("ManagerLeaveRequests");
            }

            if (leaveRequest.Status != "Pending")
            {
                TempData["ErrorMessage"] = $"Leave request is already {leaveRequest.Status.ToLower()}.";
                return RedirectToAction("ViewManagerLeaveRequest", new { id });
            }

            try
            {
                var leaveBalance = await _context.LeaveBalances
                    .FirstOrDefaultAsync(lb => lb.UserId == leaveRequest.UserId &&
                                             lb.LeaveTypeId == leaveRequest.LeaveTypeId);

                if (leaveBalance == null)
                {
                    TempData["ErrorMessage"] = "Leave balance not found for manager.";
                    return RedirectToAction("ViewManagerLeaveRequest", new { id });
                }

                if (leaveRequest.TotalDays > leaveBalance.Remaining)
                {
                    TempData["ErrorMessage"] = $"Cannot approve. Manager has only {leaveBalance.Remaining} days remaining (requested: {leaveRequest.TotalDays} days).";
                    return RedirectToAction("ViewManagerLeaveRequest", new { id });
                }

                // Update leave request
                leaveRequest.Status = "Approved";
                leaveRequest.ManagerComments = $"Approved by Admin: {comments}";
                leaveRequest.ActionDate = DateTime.Now;

                // Deduct balance
                leaveBalance.Used += leaveRequest.TotalDays;
                leaveBalance.Remaining = leaveBalance.TotalAssigned - leaveBalance.Used;

                // Create notification
                var notification = new Notification
                {
                    UserId = leaveRequest.UserId,
                    Message = $"Your {leaveRequest.LeaveType?.Name ?? "leave"} request from {leaveRequest.StartDate:dd-MMM-yyyy} to {leaveRequest.EndDate:dd-MMM-yyyy} has been APPROVED by Admin." +
                              (string.IsNullOrEmpty(comments) ? "" : $" Comments: {comments}"),
                    CreatedOn = DateTime.Now
                };
                _context.Notifications.Add(notification);

                await _context.SaveChangesAsync();
                try
                {
                    var manager = await _context.Users.FindAsync(leaveRequest.UserId);
                    var admin = await _context.Users.FirstOrDefaultAsync(u => u.Role == "Admin");

                    if (manager != null && admin != null && !string.IsNullOrEmpty(manager.Email))
                    {
                        Email.SendManagerStatus(manager.Email, manager.FullName, leaveRequest);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Email error: {ex.Message}");
                }
                TempData["SuccessMessage"] = $"Manager's leave request approved successfully for {leaveRequest.User.FullName}. Balance deducted: {leaveRequest.TotalDays} days.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error approving manager leave request: {ex.Message}";
            }

            return RedirectToAction("ManagerLeaveRequests");
        }

        // ---------------------------
        // ✅ POST: Reject Manager Leave Request
        // ---------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectManagerLeave(int id, string comments)
        {
           
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.LeaveId == id && l.User.Role == "Manager");

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Manager leave request not found.";
                return RedirectToAction("ManagerLeaveRequests");
            }

            if (leaveRequest.Status != "Pending")
            {
                TempData["ErrorMessage"] = $"Leave request is already {leaveRequest.Status.ToLower()}.";
                return RedirectToAction("ManagerLeaveRequests");
            }

            try
            {
                
                leaveRequest.Status = "Rejected";
                leaveRequest.ManagerComments = $"Rejected by Admin: {comments}";
                leaveRequest.ActionDate = DateTime.Now;

               
                var notification = new Notification
                {
                    UserId = leaveRequest.UserId,
                    Message = $"Your {leaveRequest.LeaveType?.Name ?? "leave"} request from {leaveRequest.StartDate:dd-MMM-yyyy} to {leaveRequest.EndDate:dd-MMM-yyyy} has been REJECTED by Admin." +
                              (string.IsNullOrEmpty(comments) ? "" : $" Comments: {comments}"),
                    CreatedOn = DateTime.Now
                };
                _context.Notifications.Add(notification);

                await _context.SaveChangesAsync();
                try
                {
                    var manager = await _context.Users.FindAsync(leaveRequest.UserId);
                    var admin = await _context.Users.FirstOrDefaultAsync(u => u.Role == "Admin");

                    if (manager != null && admin != null && !string.IsNullOrEmpty(manager.Email))
                    {
                        Email.SendManagerStatus(manager.Email, manager.FullName, leaveRequest);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Email error: {ex.Message}");
                }
                TempData["SuccessMessage"] = $"Manager's leave request rejected for {leaveRequest.User.FullName}. No balance deducted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error rejecting manager leave request: {ex.Message}";
            }

            return RedirectToAction("ManagerLeaveRequests");
        }

        // ---------------------------
        // ✅ GET: All Leave Requests
        // ---------------------------
        public async Task<IActionResult> AllLeaveRequests()
        {
           
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var allLeaves = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.User)
                    .ThenInclude(u => u.Manager) 
                .Include(l => l.LeaveType)
                .OrderByDescending(l => l.AppliedOn)
                .ToListAsync();

            return View(allLeaves);
        }

        // ---------------------------
        // ✅ GET: View Any Leave Request
        // ---------------------------
        public async Task<IActionResult> ViewLeaveRequest(int id)
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var leaveRequest = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.User)
                    .ThenInclude(u => u.Manager) 
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.LeaveId == id);

            if (leaveRequest == null)
            {
                TempData["ErrorMessage"] = "Leave request not found.";
                return RedirectToAction("AllLeaveRequests");
            }

            var leaveBalance = await _context.LeaveBalances
                .FirstOrDefaultAsync(lb => lb.UserId == leaveRequest.UserId &&
                                         lb.LeaveTypeId == leaveRequest.LeaveTypeId);

            ViewBag.LeaveBalance = leaveBalance;
            ViewBag.AvailableBalance = leaveBalance?.Remaining ?? 0;

            return View(leaveRequest);
        }


        // ------------------------------------------
        // Users CRUD//YE USER CREATE YA UPDATE KREGA
        // ------------------------------------------

        public async Task<IActionResult> ManageUser(int? id)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            UserViewModel model; //model initialiszation ismei sirf wou fields hain jo view mei show krne.
            //UserViewModel ka variable declare kiya → ye view ke liye data carry karega.


            if (id == null)
            {
                model = new UserViewModel(); //empty ViewModel object banate hain.
            }
            else
            {

                var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == id);
                if (user == null) return NotFound();

                model = new UserViewModel
                {
                    UserId = user.UserId,
                    FullName = user.FullName,
                    Email = user.Email,
                    Role = user.Role,
                    DepartmentId = user.DepartmentId,
                    ManagerId = user.ManagerId,
                    IsActive = user.IsActive
                };
            }

            await PopulateDropdownsAsync(model);
            return View(model);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ManageUser(UserViewModel model)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            // Password rules
            if (model.UserId == 0) //new user hai
            {
                if (string.IsNullOrWhiteSpace(model.Password))
                    ModelState.AddModelError("Password", "Password is required.");

                if (model.Password != model.ConfirmPassword)
                    ModelState.AddModelError("ConfirmPassword", "Passwords do not match.");
            }
            else
            {
                ModelState.Remove("Password");
                ModelState.Remove("ConfirmPassword");
            }

        
            if (model.Role == "Employee")
            {
                if (!model.DepartmentId.HasValue)
                    ModelState.AddModelError("DepartmentId", "Department is required.");

                if (!model.ManagerId.HasValue)
                    ModelState.AddModelError("ManagerId", "Manager is required.");
            }

            if (!ModelState.IsValid)
            {
                await PopulateDropdownsAsync(model);
                return View(model);
            }

            try
            {
                if (model.UserId == 0)
                {
                    var user = new User
                    {
                        FullName = model.FullName,
                        Email = model.Email,
                        Role = model.Role,
                        DepartmentId = model.DepartmentId,
                        ManagerId = model.ManagerId,
                        DateOfJoining = DateTime.Now,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(model.Password!),
                        IsActive = true
                    };

                    _context.Users.Add(user);
                    await _context.SaveChangesAsync();

                    TempData["SuccessMessage"] = "User created successfully!";
                }
                else
                {
                    var user = await _context.Users.FindAsync(model.UserId);
                    if (user == null) return NotFound();

                    user.FullName = model.FullName;
                    user.Email = model.Email;
                    user.Role = model.Role;
                    user.DepartmentId = model.DepartmentId;
                    user.ManagerId = model.ManagerId;
                    user.IsActive = model.IsActive;

                    if (!string.IsNullOrWhiteSpace(model.Password))
                    {
                        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(model.Password);
                    }

                    await _context.SaveChangesAsync();

                    TempData["SuccessMessage"] = "User updated successfully!";
                }

                return RedirectToAction("Admin");
            }
            catch (Exception ex)
            {
                ModelState.AddModelError("", ex.Message);
                await PopulateDropdownsAsync(model);
                return View(model);
            }
        }

        // ---------------------------
        // Get Managers by Department API for manager dropdown
        // ---------------------------
        [HttpGet]
        public async Task<JsonResult> GetManagersByDepartment(int departmentId)
        {
            try
            {
                var managers = await _context.Users
                    .Where(u => u.Role == "Manager" && u.IsActive && u.DepartmentId == departmentId)
                    .OrderBy(u => u.FullName)
                    .Select(u => new
                    {
                        userId = u.UserId,
                        fullName = u.FullName,
                        email = u.Email,
                        departmentName = u.Department != null ? u.Department.Name : ""
                    })
                    .ToListAsync();

                return Json(new { success = true, managers });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // -------------------------------------------------------------------------
        // Get Leaves for Calendar
        //Ye API leaves ko JSON me convert karta hai taki FullCalendar me show ho, 
        //saath hi filters like department aur status apply karte hain.”
        // -------------------------------------------------------------------------
        [HttpGet]
        public async Task<JsonResult> GetLeavesForCalendar(int? departmentId = null, string status = "all")
        {
            try
            {
                Console.WriteLine($"GetLeavesForCalendar called - Dept: {departmentId}, Status: {status}");

                var query = _context.LeaveApplications
                    .Include(l => l.User)
                        .ThenInclude(u => u.Department)
                    .Include(l => l.LeaveType)
                    .AsQueryable(); //AsQueryable() ek LINQ (Language Integrated Query) method hai jo collection ko queryable bana deta hai.
                //ToListAsync() call karne pe database query execute hoti hai

                // Apply status filter
                if (!string.IsNullOrEmpty(status) && status != "all")
                {
                    query = query.Where(l => l.Status == status);
                }

                // Apply department filter
                if (departmentId.HasValue && departmentId > 0)
                {
                    query = query.Where(l => l.User.DepartmentId == departmentId.Value);
                }

                var leaves = await query
                    .OrderByDescending(l => l.AppliedOn)
                    .ToListAsync();

                Console.WriteLine($"Found {leaves.Count} leaves in database");

                
                var events = leaves.Select(l => new
                {
                    id = l.LeaveId,
                    title = $"{l.User?.FullName ?? "Unknown"} - {l.LeaveType?.Name ?? "Leave"} ({l.Status})",
                    start = l.StartDate.ToString("yyyy-MM-dd"),
                    end = l.EndDate.AddDays(1).ToString("yyyy-MM-dd"), 
                    backgroundColor = GetColorByStatus(l.Status),
                    borderColor = GetColorByStatus(l.Status),
                    textColor = "#ffffff",
                    allDay = true,
                    extendedProps = new
                    {
                        status = l.Status,
                        employee = l.User?.FullName ?? "Unknown",
                        leaveType = l.LeaveType?.Name ?? "Leave",
                        department = l.User?.Department?.Name ?? "No Department",
                        days = (l.EndDate - l.StartDate).Days + 1,
                        reason = l.Reason ?? "No reason provided",
                        appliedOn = l.AppliedOn.ToString("yyyy-MM-dd"),
                        comments = l.ManagerComments ?? "No comments"
                    }
                }).ToList();

                Console.WriteLine($"Converted to {events.Count} events");

                return Json(events);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in GetLeavesForCalendar: {ex.Message}\n{ex.StackTrace}");
                return Json(new { error = ex.Message });
            }
        }

        private string GetColorByStatus(string status)
        {
            return status.ToLower() switch
            {
                "approved" => "#22c55e",   
                "pending" => "#f59e0b",  
                "rejected" => "#ef4444",   
                _ => "#6b7280"             
            };
        }


        //(Admin users ko activate aur deactivate krsakta hai)
        public async Task<IActionResult> ToggleAdminStatus(int id)
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var currentAdminId = GetUserIdFromJwt();
            var user = await _context.Users.FindAsync(id);
            if (user == null) return NotFound();

            if (user.UserId == currentAdminId)
            {
                TempData["ErrorMessage"] = "You cannot deactivate your own account!";
                return RedirectToAction("Admin");
            }

            if (user.Role == "Admin" && user.IsActive)
            {
                var activeAdmins = await _context.Users.CountAsync(u => u.Role == "Admin" && u.IsActive && u.UserId != user.UserId);
                if (activeAdmins == 0)
                {
                    TempData["ErrorMessage"] = "Cannot deactivate the last active admin!";
                    return RedirectToAction("Admin");
                }
            }

            user.IsActive = !user.IsActive;
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Admin {(user.IsActive ? "activated" : "deactivated")} successfully!";
            return RedirectToAction("Admin");
        }

       
        public async Task<IActionResult> DeleteUser(int id)
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var user = await _context.Users.FindAsync(id);
            if (user == null) return NotFound();
            if (user.Role == "Admin")
            {
                TempData["ErrorMessage"] = "Admins cannot be deleted. Use deactivate instead.";
                return RedirectToAction("Admin");
            }

            try
            {
                var balances = await _context.LeaveBalances.Where(lb => lb.UserId == id).ToListAsync();
                _context.LeaveBalances.RemoveRange(balances);

                var leaves = await _context.LeaveApplications.Where(la => la.UserId == id).ToListAsync();
                _context.LeaveApplications.RemoveRange(leaves);

                var notis = await _context.Notifications.Where(n => n.UserId == id).ToListAsync();
                _context.Notifications.RemoveRange(notis);

                var reports = await _context.Users.Where(u => u.ManagerId == id).ToListAsync();
                foreach (var r in reports) r.ManagerId = null;

                _context.Users.Remove(user);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "User deleted successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error deleting user: {ex.Message}";
            }

            return RedirectToAction("Admin");
        }

        // ---------------------------
        // Departments CRUD
        // ---------------------------
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateDepartment(string Name)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            if (string.IsNullOrWhiteSpace(Name))
            {
                TempData["ErrorMessage"] = "Department name cannot be empty.";
                return RedirectToAction("Admin");
            }

            try
            {
                var exists = await _context.Departments.AnyAsync(d => d.Name.ToLower() == Name.Trim().ToLower());
                if (exists)
                {
                    TempData["ErrorMessage"] = "Department with the same name already exists.";
                    return RedirectToAction("Admin");
                }

                var dept = new Department { Name = Name.Trim() };
                _context.Departments.Add(dept);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "Department added successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error adding department: {ex.Message}";
            }

            return RedirectToAction("Admin");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteDepartment(int id)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var dept = await _context.Departments.FindAsync(id);
            if (dept == null)
            {
                TempData["ErrorMessage"] = "Department not found.";
                return RedirectToAction("Admin");
            }

            try
            {
                var usersInDept = await _context.Users.Where(u => u.DepartmentId == id).ToListAsync(); //sb user in this dept unke ki dept id null krde
                foreach (var u in usersInDept) u.DepartmentId = null;

                _context.Departments.Remove(dept);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "Department deleted successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error deleting department: {ex.Message}";
            }

            return RedirectToAction("Admin");
        }
        //AJAX ke through sirf active managers laata hai dropdown ke liye
        [HttpGet]
        public async Task<JsonResult> GetManagers()
        {
            try
            {
                var managers = await _context.Users
                    .Where(u => u.Role == "Manager" && u.IsActive)
                    .Select(u => new { u.UserId, u.FullName })
                    .ToListAsync();

                return Json(managers);
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }

        // ---------------------------
        // Helpers
        // ---------------------------

        //UserViewModel model mei current user ka data hai
        private async Task PopulateDropdownsAsync(UserViewModel model)
        {
            ViewBag.RoleList = new List<SelectListItem>
    {
        new SelectListItem { Text = "Admin", Value = "Admin", Selected = model.Role == "Admin" },
        new SelectListItem { Text = "Manager", Value = "Manager", Selected = model.Role == "Manager" },
        new SelectListItem { Text = "Employee", Value = "Employee", Selected = model.Role == "Employee" }
    };

            var departments = await _context.Departments.ToListAsync();
            ViewBag.DepartmentList = new SelectList(departments, "DepartmentId", "Name", model.DepartmentId);

            var managers = await _context.Users
                .Where(u => u.Role == "Manager" && u.IsActive)
                .ToListAsync();

            ViewBag.ManagerList = new SelectList(managers, "UserId", "FullName", model.ManagerId);
        }


        //Existing users ke liye balance banae ke liye jab hum naye type of leve introduce krte hain
        [HttpGet]
        public async Task<IActionResult> CreateBalancesForExistingUsers()
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            try
            {
                
                var users = await _context.Users
                    .Where(u => u.Role != "Admin" && u.IsActive)
                    .ToListAsync();

                var leaveTypes = await _context.LeaveTypes.ToListAsync();
                int createdCount = 0;

                foreach (var user in users)
                {
                    // Check if user already has leave balances
                    var hasBalances = await _context.LeaveBalances
                        .AnyAsync(b => b.UserId == user.UserId);

                    if (!hasBalances)
                    {
                        foreach (var leaveType in leaveTypes)
                        {
                            var balance = new LeaveBalance
                            {
                                UserId = user.UserId,
                                LeaveTypeId = leaveType.LeaveTypeId,
                                TotalAssigned = leaveType.MaxPerYear,
                                Used = 0,
                                Remaining = leaveType.MaxPerYear
                            };
                            _context.LeaveBalances.Add(balance);
                        }
                        createdCount++;
                    }
                }

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Leave balances created for {createdCount} non-admin users successfully!";
                return RedirectToAction("Admin");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error: {ex.Message}";
                return RedirectToAction("Admin");
            }
        }

     
        [HttpGet]
        public async Task<IActionResult> TestCalendarData()
        {
            try
            {
                var leaves = await _context.LeaveApplications
                    .Include(l => l.User)
                    .Include(l => l.LeaveType)
                    .Take(5)
                    .ToListAsync();

                return Json(new
                {
                    count = leaves.Count,
                    leaves = leaves.Select(l => new
                    {
                        id = l.LeaveId,
                        employee = l.User?.FullName,
                        type = l.LeaveType?.Name,
                        status = l.Status,
                        start = l.StartDate.ToString("yyyy-MM-dd"),
                        end = l.EndDate.ToString("yyyy-MM-dd")
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }

        [HttpGet]
        public async Task<JsonResult> GetCalendarStats()
        {
            try
            {
                var total = await _context.LeaveApplications.CountAsync();
                var approved = await _context.LeaveApplications.CountAsync(l => l.Status == "Approved");
                var pending = await _context.LeaveApplications.CountAsync(l => l.Status == "Pending");
                var rejected = await _context.LeaveApplications.CountAsync(l => l.Status == "Rejected");

                return Json(new
                {
                    total,
                    approved,
                    pending,
                    rejected
                });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }


        [HttpPost]
        public async Task<JsonResult> UpdateLeaveStatus(int id, string status, string comments = "")
        {
            try
            {
                
                if (!IsAdmin())
                    return Json(new { success = false, message = "Unauthorized" });

                var leave = await _context.LeaveApplications
                    .Include(l => l.User)
                    .Include(l => l.LeaveType)
                    .FirstOrDefaultAsync(l => l.LeaveId == id);

                if (leave == null)
                    return Json(new { success = false, message = "Leave not found" });

                if (leave.Status == status)
                    return Json(new { success = false, message = $"Leave is already {status}" });

                // Existing balance ki haalat check krou ke leave approve wali state hai ya nhi
                if (status == "Approved")
                {
                    var balance = await _context.LeaveBalances
                        .FirstOrDefaultAsync(b => b.UserId == leave.UserId &&
                                                b.LeaveTypeId == leave.LeaveTypeId);

                    if (balance == null)
                        return Json(new { success = false, message = "Leave balance not found" });

                    if (leave.TotalDays > balance.Remaining)
                        return Json(new { success = false, message = $"Insufficient balance. Available: {balance.Remaining}, Requested: {leave.TotalDays}" });

                   
                    balance.Used += leave.TotalDays;
                    balance.Remaining = balance.TotalAssigned - balance.Used;
                }

                leave.Status = status;
                leave.ManagerComments = $"Updated via Calendar: {comments}";
                leave.ActionDate = DateTime.Now;

               
                //var notification = new Notification
                //{
                //    UserId = leave.UserId,
                //    Message = $"Your {leave.LeaveType?.Name ?? "leave"} status has been changed to {status} by Admin.",
                //    CreatedOn = DateTime.Now
                //};
                //_context.Notifications.Add(notification);

                await _context.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    message = $"Leave status updated to {status}",
                    color = GetColorByStatus(status)
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        
        [HttpGet]
        public async Task<JsonResult> DebugDatabaseLeaves()
        {
            try
            {
                var leaves = await _context.LeaveApplications
                    .Include(l => l.User)
                    .Include(l => l.LeaveType)
                    .OrderByDescending(l => l.AppliedOn)
                    .ToListAsync();

                return Json(new
                {
                    totalCount = leaves.Count,
                    leaves = leaves.Select(l => new
                    {
                        id = l.LeaveId,
                        employee = l.User?.FullName,
                        leaveType = l.LeaveType?.Name,
                        status = l.Status,
                        start = l.StartDate.ToString("yyyy-MM-dd"),
                        end = l.EndDate.ToString("yyyy-MM-dd"),
                        days = (l.EndDate - l.StartDate).Days + 1,
                        applied = l.AppliedOn.ToString("yyyy-MM-dd")
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }

        // ---------------------------
        // ✅ NEW: Leave Policy Management Actions
        // ---------------------------

        // GET: Leave Policies List
        public async Task<IActionResult> LeavePolicies()
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var leaveTypes = await _context.LeaveTypes
                .OrderBy(l => l.Name)
                .ToListAsync();

            return View(leaveTypes);
        }

        // GET: Create/Edit Leave Policy
        public async Task<IActionResult> ManageLeavePolicy(int? id)
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            LeaveType model;
            if (id == null)
            {
                model = new LeaveType();
            }
            else
            {
                model = await _context.LeaveTypes.FindAsync(id);
                if (model == null) return NotFound();
            }

            return View(model);
        }

        // POST: Create/Edit Leave Policy
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ManageLeavePolicy(LeaveType model)
        {
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            if (!ModelState.IsValid)//saar required/ no null/ maxlength validations satisfied hai ya nhi
                return View(model);

            try
            {
                
                var existing = await _context.LeaveTypes
                    .AnyAsync(l => l.Name.ToLower() == model.Name.ToLower() &&
                                  l.LeaveTypeId != model.LeaveTypeId);

                if (existing)
                {
                    ModelState.AddModelError("Name", "Leave type with this name already exists.");
                    return View(model);
                }

                if (model.LeaveTypeId == 0)
                {
                    _context.LeaveTypes.Add(model);
                    await _context.SaveChangesAsync();
                    await CreateLeaveBalancesForAllUsers(model.LeaveTypeId);

                    TempData["SuccessMessage"] = $"Leave type '{model.Name}' added successfully!";
                }
                else
                {
                    
                    var existingType = await _context.LeaveTypes.FindAsync(model.LeaveTypeId);
                    if (existingType == null) return NotFound();

                    // Store old max value for balance update
                    int oldMax = existingType.MaxPerYear;
                    existingType.Name = model.Name;
                    existingType.MaxPerYear = model.MaxPerYear;

                    await _context.SaveChangesAsync();

                    // Update leave balances if MaxPerYear changed
                    if (oldMax != model.MaxPerYear)
                    {
                        await UpdateLeaveBalances(model.LeaveTypeId, oldMax, model.MaxPerYear);
                    }

                    TempData["SuccessMessage"] = $"Leave type '{model.Name}' updated successfully!";
                }

                return RedirectToAction("LeavePolicies");
            }
            catch (DbUpdateException ex)
            {
                ModelState.AddModelError("", $"Database error: {ex.InnerException?.Message ?? ex.Message}");
                return View(model);
            }
            catch (Exception ex)
            {
                ModelState.AddModelError("", $"Unexpected error: {ex.Message}");
                return View(model);
            }
        }

        // POST: Delete Leave Policy
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteLeavePolicy(int id)
        { 
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            try
            {
                var leaveType = await _context.LeaveTypes
                    .FirstOrDefaultAsync(l => l.LeaveTypeId == id);

                if (leaveType == null)
                {
                    TempData["ErrorMessage"] = "Leave type not found.";
                    return RedirectToAction("LeavePolicies");
                }

                // check krte hain ke is leavetype se koi application system ke andar hai ya nhi
                bool hasApplications = await _context.LeaveApplications
                    .AnyAsync(la => la.LeaveTypeId == id);

                if (hasApplications)
                {
                    int appCount = await _context.LeaveApplications
                        .CountAsync(la => la.LeaveTypeId == id);

                    TempData["ErrorMessage"] = $"Cannot delete '{leaveType.Name}' because it is being used in {appCount} leave application(s).";
                    return RedirectToAction("LeavePolicies");
                }

                
                var balances = await _context.LeaveBalances
                    .Where(lb => lb.LeaveTypeId == id)
                    .ToListAsync();

                if (balances.Any())
                {
                    _context.LeaveBalances.RemoveRange(balances);
                }

                
                _context.LeaveTypes.Remove(leaveType);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Leave type '{leaveType.Name}' deleted successfully!";
            }
            catch (DbUpdateException ex)
            {
                
                TempData["ErrorMessage"] = $"Cannot delete leave type. It may be in use. Error: {ex.InnerException?.Message ?? ex.Message}";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error deleting leave type: {ex.Message}";
            }

            return RedirectToAction("LeavePolicies");
        }

        // Helper: Create leave balances for all users EXCEPT Admin jb koi naye leave Type atee
        private async Task CreateLeaveBalancesForAllUsers(int leaveTypeId)
        {
            
            var users = await _context.Users
                .Where(u => u.Role != "Admin" && u.IsActive)
                .ToListAsync();

            var leaveType = await _context.LeaveTypes.FindAsync(leaveTypeId);

            if (leaveType == null) return;

            foreach (var user in users)
            {
                // Check if balance already exists
                var existingBalance = await _context.LeaveBalances
                    .FirstOrDefaultAsync(b => b.UserId == user.UserId &&
                                             b.LeaveTypeId == leaveTypeId);

                if (existingBalance == null)
                {
                    var balance = new LeaveBalance
                    {
                        UserId = user.UserId,
                        LeaveTypeId = leaveTypeId,
                        TotalAssigned = leaveType.MaxPerYear,
                        Used = 0,
                        Remaining = leaveType.MaxPerYear
                    };
                    _context.LeaveBalances.Add(balance);
                }
            }

            await _context.SaveChangesAsync();
        }

        // Helper: Update leave balances when MaxPerYear changes (Exclude Admin)
        private async Task UpdateLeaveBalances(int leaveTypeId, int oldMax, int newMax)
        {
            
            var balances = await _context.LeaveBalances
                .Include(lb => lb.User)
                .Where(lb => lb.LeaveTypeId == leaveTypeId &&
                            lb.User.Role != "Admin") 
                .ToListAsync();

            foreach (var balance in balances)
            {
                
                int difference = newMax - oldMax;
                balance.TotalAssigned = newMax;
                balance.Remaining = Math.Max(0, balance.Remaining + difference);

                
                if (balance.Used > newMax)
                {
                    balance.Used = newMax;
                    balance.Remaining = 0;
                }
            }

            await _context.SaveChangesAsync();
        }


        // ---------------------------
        // ✅ NEW: Comprehensive Admin Report (All in One) - FIXED VERSION
        // ---------------------------
        public async Task<IActionResult> Reports()
        {
            
            if (!IsAdmin())
                return RedirectToAction("Index", "Home");

            var currentYear = DateTime.Now.Year;
            var currentMonth = DateTime.Now.Month;

            // ========== SECTION 1: ORGANIZATION SUMMARY ==========
            ViewBag.TotalActiveEmployees = await _context.Users
                .CountAsync(u => u.Role == "Employee" && u.IsActive);
            ViewBag.TotalActiveManagers = await _context.Users
                .CountAsync(u => u.Role == "Manager" && u.IsActive);
            ViewBag.TotalDepartments = await _context.Departments.CountAsync();
            ViewBag.TotalLeaveTypes = await _context.LeaveTypes.CountAsync();

            // Current Month Statistics
            ViewBag.CurrentMonthLeaves = await _context.LeaveApplications
                .CountAsync(l => l.StartDate.Month == currentMonth &&
                                l.StartDate.Year == currentYear);
            ViewBag.CurrentMonthApproved = await _context.LeaveApplications
                .CountAsync(l => l.StartDate.Month == currentMonth &&
                                l.StartDate.Year == currentYear &&
                                l.Status == "Approved");
            ViewBag.CurrentMonthPending = await _context.LeaveApplications
                .CountAsync(l => l.StartDate.Month == currentMonth &&
                                l.StartDate.Year == currentYear &&
                                l.Status == "Pending");

            // ========== SECTION 2: YEAR-WISE STATISTICS ==========
            var yearWiseStats = await _context.LeaveApplications
                .Where(l => l.StartDate.Year >= currentYear - 2) // Last 3 years
                .GroupBy(l => l.StartDate.Year)
                .Select(g => new
                {
                    Year = g.Key,
                    TotalLeaves = g.Count(),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected"),
                    TotalDays = g.Sum(x => x.TotalDays),
                    AvgDays = g.Average(x => x.TotalDays)
                })
                .OrderByDescending(g => g.Year)
                .ToListAsync();

            ViewBag.YearWiseStats = yearWiseStats;

            // ========== SECTION 3: DEPARTMENT-WISE ANALYSIS ==========
            var deptStats = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Where(l => l.StartDate.Year == currentYear)
                .GroupBy(l => l.User.Department.Name)
                .Select(g => new
                {
                    Department = g.Key ?? "No Department",
                    EmployeeCount = g.Select(x => x.UserId).Distinct().Count(),
                    TotalLeaves = g.Count(),
                    TotalDays = g.Sum(x => x.TotalDays),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected"),
                    AvgDays = g.Average(x => x.TotalDays)
                })
                .OrderByDescending(g => g.TotalLeaves)
                .ToListAsync();

            ViewBag.DepartmentStats = deptStats;

            // ========== SECTION 4: ALL USERS LEAVE REPORT (Employees + Managers) ==========
            var allUsersLeaveReport = await _context.LeaveApplications
                .Include(l => l.User)
                    .ThenInclude(u => u.Department)
                .Include(l => l.User.Manager)
                .Where(l => l.StartDate.Year == currentYear &&
                            l.User.Role != "Admin") 
                .GroupBy(l => new {
                    UserId = l.UserId,
                    FullName = l.User.FullName,
                    Role = l.User.Role,
                    Department = l.User.Department.Name,
                    ManagerName = l.User.Manager.FullName
                })
                .Select(g => new
                {
                    UserId = g.Key.UserId,
                    UserName = g.Key.FullName,
                    Role = g.Key.Role,
                    Department = g.Key.Department,
                    ManagerName = g.Key.ManagerName,
                    TotalLeaves = g.Count(),
                    TotalDays = g.Sum(x => x.TotalDays),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected"),
                    ApprovalRate = (g.Count(x => x.Status == "Approved") * 100.0) / (g.Count() > 0 ? g.Count() : 1)
                })
                .OrderByDescending(g => g.TotalDays)
                .ThenBy(g => g.UserName)
                .ToListAsync();

            
            var allActiveUsers = await _context.Users
                .Include(u => u.Department)
                .Include(u => u.Manager)
                .Where(u => u.Role != "Admin" && u.IsActive) 
                .Select(u => new
                {
                    UserId = u.UserId,
                    UserName = u.FullName,
                    Role = u.Role,
                    Department = u.Department.Name,
                    ManagerName = u.Manager.FullName
                })
                .ToListAsync();

            var completeUserReports = new List<dynamic>();

            foreach (var user in allActiveUsers)
            {
                // Find user's leave report
                var userLeaveReport = allUsersLeaveReport
                    .FirstOrDefault(r => r.UserId == user.UserId);

                if (userLeaveReport != null)
                {
                    completeUserReports.Add(userLeaveReport);
                }
                else
                {
                    
                    completeUserReports.Add(new
                    {
                        user.UserId,
                        user.UserName,
                        user.Role,
                        user.Department,
                        user.ManagerName,
                        TotalLeaves = 0,
                        TotalDays = 0,
                        Approved = 0,
                        Pending = 0,
                        Rejected = 0,
                        ApprovalRate = 0.0
                    });
                }
            }

            ViewBag.AllUsersLeaveReport = completeUserReports
                .OrderByDescending(u => u.TotalDays)
                .ThenBy(u => u.UserName)
                .ToList();

           

            // ========== SECTION 5: LEAVE TYPE DISTRIBUTION ==========
            var leaveTypeStats = await _context.LeaveApplications
                .Include(l => l.LeaveType)
                .Where(l => l.StartDate.Year == currentYear)
                .GroupBy(l => new { l.LeaveTypeId, l.LeaveType.Name })
                .Select(g => new
                {
                    LeaveTypeId = g.Key.LeaveTypeId,
                    LeaveType = g.Key.Name,
                    Count = g.Count(),
                    TotalDays = g.Sum(x => x.TotalDays),
                    AvgDays = g.Average(x => x.TotalDays),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending")
                })
                .OrderByDescending(g => g.Count)
                .ToListAsync();

            ViewBag.LeaveTypeStats = leaveTypeStats;

            // ========== SECTION 6: MONTHLY TRENDS ==========
            var monthlyTrends = await _context.LeaveApplications
                .Where(l => l.StartDate.Year == currentYear)
                .GroupBy(l => l.StartDate.Month)
                .Select(g => new
                {
                    Month = g.Key,
                    Total = g.Count(),
                    Approved = g.Count(x => x.Status == "Approved"),
                    Pending = g.Count(x => x.Status == "Pending"),
                    Rejected = g.Count(x => x.Status == "Rejected")
                })
                .OrderBy(g => g.Month)
                .ToListAsync();

            ViewBag.MonthlyTrends = monthlyTrends;

            // ========== SECTION 7: PENDING REQUESTS SUMMARY ==========
            var pendingRequests = await _context.LeaveApplications
                .Include(l => l.User)
                .Include(l => l.LeaveType)
                .Where(l => l.Status == "Pending")
                .ToListAsync();

            var pendingSummary = pendingRequests
                .GroupBy(l => l.User.Role)
                .Select(g => new
                {
                    Role = g.Key,
                    Count = g.Count(),
                    Employees = g.Select(x => new
                    {
                        Name = x.User.FullName,
                        LeaveType = x.LeaveType.Name,
                        Days = x.TotalDays
                    }).Take(5).ToList() 
                })
                .ToList();

            ViewBag.PendingSummary = pendingSummary;

            return View();
        }
    }
}