use crate::MediaError;
use std::io::{self, Read};
use std::process::{Child, ChildStderr, ChildStdout, Command, ExitStatus, Output, Stdio};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

#[cfg(windows)]
mod win32 {
    use crate::MediaError;
    use std::ffi::c_void;
    use std::os::windows::io::AsRawHandle;
    use std::process::Child;
    use windows_sys::Win32::Foundation::{
        CloseHandle, GetLastError, HANDLE, INVALID_HANDLE_VALUE, STILL_ACTIVE, WAIT_TIMEOUT,
    };
    use windows_sys::Win32::System::JobObjects::{
        AssignProcessToJobObject, CreateJobObjectW, JobObjectExtendedLimitInformation,
        SetInformationJobObject, JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
    };
    use windows_sys::Win32::System::Threading::{
        GetExitCodeProcess, OpenProcess, WaitForSingleObject, PROCESS_QUERY_LIMITED_INFORMATION,
        PROCESS_SYNCHRONIZE,
    };

    /// RAII Win32 Job Object configured with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.
    /// Dropping this handle closes the kernel object and terminates all assigned
    /// processes and their descendant trees immediately (0 orphan guarantee).
    pub struct JobObject {
        handle: HANDLE,
    }

    // SAFETY: Win32 kernel Job Object handles are process-wide and may be sent
    // between threads or closed from any thread. Mutation requires `&mut self` / Drop.
    unsafe impl Send for JobObject {}
    unsafe impl Sync for JobObject {}

    impl JobObject {
        pub fn new_kill_on_close() -> Result<Self, MediaError> {
            let handle = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
            if handle.is_null() || handle == INVALID_HANDLE_VALUE {
                let err = unsafe { GetLastError() };
                return Err(MediaError::JobObject(format!(
                    "CreateJobObjectW failed with Win32 error {err}"
                )));
            }

            let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = unsafe { std::mem::zeroed() };
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            let ok = unsafe {
                SetInformationJobObject(
                    handle,
                    JobObjectExtendedLimitInformation,
                    (&info as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast::<c_void>(),
                    std::mem::size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                )
            };
            if ok == 0 {
                let err = unsafe { GetLastError() };
                unsafe {
                    CloseHandle(handle);
                }
                return Err(MediaError::JobObject(format!(
                    "SetInformationJobObject(KILL_ON_JOB_CLOSE) failed with Win32 error {err}"
                )));
            }

            Ok(Self { handle })
        }

        pub fn assign_child(&self, child: &Child) -> Result<(), MediaError> {
            let proc_handle = child.as_raw_handle() as HANDLE;
            let ok = unsafe { AssignProcessToJobObject(self.handle, proc_handle) };
            if ok == 0 {
                let err = unsafe { GetLastError() };
                return Err(MediaError::JobObject(format!(
                    "AssignProcessToJobObject(pid={}) failed with Win32 error {err}",
                    child.id()
                )));
            }
            Ok(())
        }
    }

    impl Drop for JobObject {
        fn drop(&mut self) {
            if !self.handle.is_null() && self.handle != INVALID_HANDLE_VALUE {
                unsafe {
                    CloseHandle(self.handle);
                }
                self.handle = std::ptr::null_mut();
            }
        }
    }

    /// Checks whether a Windows process with `pid` is still running.
    pub fn is_process_alive(pid: u32) -> bool {
        if pid == 0 {
            return false;
        }
        let handle = unsafe {
            OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE, 0, pid)
        };
        if handle.is_null() || handle == INVALID_HANDLE_VALUE {
            return false;
        }

        let wait_res = unsafe { WaitForSingleObject(handle, 0) };
        let alive = if wait_res != WAIT_TIMEOUT {
            false
        } else {
            let mut exit_code: u32 = 0;
            let ok = unsafe { GetExitCodeProcess(handle, &mut exit_code) };
            ok != 0 && exit_code == STILL_ACTIVE as u32
        };

        unsafe {
            CloseHandle(handle);
        }
        alive
    }
}

#[cfg(windows)]
pub use win32::{is_process_alive, JobObject};

#[cfg(not(windows))]
pub struct JobObject;

#[cfg(not(windows))]
impl JobObject {
    pub fn new_kill_on_close() -> Result<Self, MediaError> {
        Ok(Self)
    }

    pub fn assign_child(&self, _child: &Child) -> Result<(), MediaError> {
        Ok(())
    }
}

#[cfg(not(windows))]
pub fn is_process_alive(_pid: u32) -> bool {
    false
}

/// Thread-safe handle that closes the shared Win32 `JobObject` on demand to abort
/// blocking child pipe I/O immediately without risking a double-close or drop deadlock.
#[derive(Clone)]
pub struct JobKillTrigger {
    job: Arc<Mutex<Option<JobObject>>>,
}

impl JobKillTrigger {
    pub fn kill_now(&self) {
        if let Ok(mut guard) = self.job.lock() {
            // Dropping JobObject closes the Win32 handle -> JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
            drop(guard.take());
        }
    }
}

/// Child process bound to a Win32 `JobObject` with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.
///
/// Dropping `ManagedChild` always closes the shared `JobObject` handle first (if not
/// already closed by a `JobKillTrigger`), triggering OS-level termination of the entire
/// child process tree without relying on `Child::kill`, and then reaps the exited process.
pub struct ManagedChild {
    job: Arc<Mutex<Option<JobObject>>>,
    child: Child,
}

impl ManagedChild {
    pub fn spawn(cmd: &mut Command) -> Result<Self, MediaError> {
        let job = JobObject::new_kill_on_close()?;

        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            use windows_sys::Win32::System::Threading::CREATE_NO_WINDOW;
            cmd.creation_flags(CREATE_NO_WINDOW);
        }

        let mut child = cmd.spawn()?;
        if let Err(err) = job.assign_child(&child) {
            // Only fail if the process is still running; a tiny command might have exited
            // before assignment, in which case there is no surviving process to leak.
            match child.try_wait() {
                Ok(Some(_)) => {}
                _ => {
                    let _ = child.kill();
                    let _ = child.wait();
                    return Err(err);
                }
            }
        }

        Ok(Self {
            job: Arc::new(Mutex::new(Some(job))),
            child,
        })
    }

    pub fn pid(&self) -> u32 {
        self.child.id()
    }

    pub fn take_stdout(&mut self) -> Option<ChildStdout> {
        self.child.stdout.take()
    }

    pub fn take_stderr(&mut self) -> Option<ChildStderr> {
        self.child.stderr.take()
    }

    /// Returns a shared trigger that can terminate the Win32 Job Object from another thread
    /// to unblock blocking stdout/stderr reads immediately.
    pub fn kill_trigger(&self) -> JobKillTrigger {
        JobKillTrigger {
            job: Arc::clone(&self.job),
        }
    }

    pub fn try_wait(&mut self) -> io::Result<Option<ExitStatus>> {
        self.child.try_wait()
    }

    pub fn wait(&mut self) -> io::Result<ExitStatus> {
        self.child.wait()
    }
}

impl Drop for ManagedChild {
    fn drop(&mut self) {
        // Close JobObject first (if still open) so Win32 JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        // kills the entire process tree immediately, then reap the exited child handle.
        if let Ok(mut guard) = self.job.lock() {
            drop(guard.take());
        }
        let _ = self.child.wait();
    }
}

/// Runs a command inside a Win32 Job Object with a strict timeout and concurrent
/// stdout/stderr draining to prevent Windows pipe-buffer deadlocks.
pub fn run_command_with_timeout(cmd: &mut Command, timeout: Duration) -> Result<Output, MediaError> {
    let command_label = format!("{:?}", cmd.get_program());
    cmd.stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());

    let mut managed = ManagedChild::spawn(cmd)?;
    let stdout_pipe = managed.take_stdout();
    let stderr_pipe = managed.take_stderr();

    let stdout_thread = std::thread::spawn(move || {
        let mut buf = Vec::new();
        if let Some(mut pipe) = stdout_pipe {
            let _ = pipe.read_to_end(&mut buf);
        }
        buf
    });

    let stderr_thread = std::thread::spawn(move || {
        let mut buf = Vec::new();
        if let Some(mut pipe) = stderr_pipe {
            let _ = pipe.read_to_end(&mut buf);
        }
        buf
    });

    let deadline = Instant::now() + timeout;
    let status = loop {
        if let Some(status) = managed.try_wait()? {
            break status;
        }
        if Instant::now() >= deadline {
            // Dropping `managed` closes the JobObject handle -> kernel kills child tree,
            // breaking stdout/stderr pipes so reader threads exit cleanly.
            drop(managed);
            let _ = stdout_thread.join();
            let _ = stderr_thread.join();
            return Err(MediaError::Timeout {
                command: command_label,
                timeout_ms: timeout.as_millis() as u64,
            });
        }
        std::thread::sleep(Duration::from_millis(5));
    };

    drop(managed);
    let stdout = stdout_thread.join().unwrap_or_default();
    let stderr = stderr_thread.join().unwrap_or_default();

    Ok(Output {
        status,
        stdout,
        stderr,
    })
}
