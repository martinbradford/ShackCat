/* Test only: gives a pseudo-terminal the modem-control lines of a real serial port, so that
   .NET's SerialPort accepts it. Loaded into the test server with LD_PRELOAD. */
#define _GNU_SOURCE
#include <stdarg.h>
#include <sys/ioctl.h>
#include <sys/syscall.h>
#include <unistd.h>

int ioctl(int fd, unsigned long request, ...)
{
    va_list arguments;
    va_start(arguments, request);
    void *value = va_arg(arguments, void *);
    va_end(arguments);
    if (request == TIOCMGET)
    {
        *(int *)value = TIOCM_CTS;      /* ready to receive, as the Pico is */
        return 0;
    }
    if (request == TIOCMSET || request == TIOCMBIS || request == TIOCMBIC)
        return 0;
    /* A pseudo-terminal stays exclusive while its master is open; a real port doesn't. */
    if (request == TIOCEXCL)
        return 0;
    return syscall(SYS_ioctl, fd, request, value);
}
