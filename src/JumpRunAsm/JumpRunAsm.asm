; Dev GUID-only, fire-and-forget sender. No CRT, pipe, launch, log or retry.
option casemap:none
EXTERN __imp_GetCommandLineW:QWORD
EXTERN __imp_CommandLineToArgvW:QWORD
EXTERN __imp_LocalFree:QWORD
EXTERN __imp_LocalAlloc:QWORD
EXTERN __imp_GetModuleFileNameW:QWORD
EXTERN __imp_FindWindowExW:QWORD
EXTERN __imp_GetWindowThreadProcessId:QWORD
EXTERN __imp_OpenProcess:QWORD
EXTERN __imp_ProcessIdToSessionId:QWORD
EXTERN __imp_GetCurrentProcessId:QWORD
EXTERN __imp_GetCurrentProcess:QWORD
EXTERN __imp_QueryFullProcessImageNameW:QWORD
EXTERN __imp_CompareStringOrdinal:QWORD
EXTERN __imp_OpenProcessToken:QWORD
EXTERN __imp_GetTokenInformation:QWORD
EXTERN __imp_EqualSid:QWORD
EXTERN __imp_CloseHandle:QWORD
EXTERN __imp_IsWindow:QWORD
EXTERN __imp_WaitForSingleObject:QWORD
EXTERN __imp_PostMessageW:QWORD
EXTERN __imp_ExitProcess:QWORD
PUBLIC EntryPoint
.const
RelocationAnchor dq OFFSET EntryPoint
INCLUDE RunWindowClass.g.inc
Verb dw 45,45,114,117,110,45,105,116,101,109,0
.code
EntryPoint PROC FRAME
 push rbx
 .pushreg rbx
 push rsi
 .pushreg rsi
 push rdi
 .pushreg rdi
 push r12
 .pushreg r12
 push r13
 .pushreg r13
 push r14
 .pushreg r14
 push r15
 .pushreg r15
 sub rsp,80h
 .allocstack 80h
 .endprolog
 xor ebx,ebx
 xor esi,esi
 xor edi,edi
 xor r14d,r14d
 call qword ptr [__imp_GetCommandLineW]
 mov rcx,rax
 lea rdx,[rsp+30h]
 call qword ptr [__imp_CommandLineToArgvW]
 mov rsi,rax
 test rax,rax
 jz finish
 cmp dword ptr [rsp+30h],3
 jne finish
 mov rdx,[rsi+8]
 lea r8,Verb
compare_verb:
 movzx eax,word ptr [rdx]
 cmp ax,word ptr [r8]
 jne finish
 add rdx,2
 add r8,2
 test eax,eax
 jnz compare_verb
 mov rdx,[rsi+16]
 xor r12d,r12d
 xor r13d,r13d
 xor r10d,r10d
parse_guid:
 movzx eax,word ptr [rdx+r10*2]
 cmp eax,'0'
 jb finish
 cmp eax,'9'
 jbe decimal_digit
 or eax,20h
 sub eax,'a'
 cmp eax,5
 ja finish
 add eax,10
 jmp append_digit
decimal_digit:
 sub eax,'0'
append_digit:
 cmp r10d,16
 jae low_half
 shl r12,4
 or r12,rax
 jmp next_digit
low_half:
 shl r13,4
 or r13,rax
next_digit:
 inc r10d
 cmp r10d,32
 jb parse_guid
 cmp word ptr [rdx+64],0
 jne finish
 ; Path buffers (2*65536) and two bounded TOKEN_USER buffers.
 mov ecx,40h
 mov edx,20400h
 call qword ptr [__imp_LocalAlloc]
 mov rdi,rax
 test rax,rax
 jz finish
 xor ecx,ecx
 mov rdx,rdi
 mov r8d,32768
 call qword ptr [__imp_GetModuleFileNameW]
 test eax,eax
 jz finish
 cmp eax,32768
 jae finish
 mov ecx,eax
find_separator:
 dec ecx
 js finish
 cmp word ptr [rdi+rcx*2],5ch
 jne find_separator
 inc ecx
 lea rdx,[rdi+rcx*2]
 lea r8,ReceiverExe
copy_name:
 cmp ecx,32767
 jae finish
 mov ax,word ptr [r8]
 mov word ptr [rdx],ax
 add rdx,2
 add r8,2
 inc ecx
 test ax,ax
 jnz copy_name
 mov rcx,-3
 xor edx,edx
 lea r8,WindowClass
 xor r9d,r9d
 call qword ptr [__imp_FindWindowExW]
 mov r15,rax
 test rax,rax
 jz finish
 mov rcx,r15
 lea rdx,[rsp+40h]
 call qword ptr [__imp_GetWindowThreadProcessId]
 test eax,eax
 jz finish
 mov ecx,101000h ; QUERY_LIMITED_INFORMATION | SYNCHRONIZE
 xor edx,edx
 mov r8d,[rsp+40h]
 call qword ptr [__imp_OpenProcess]
 mov rbx,rax
 test rax,rax
 jz finish
 mov ecx,[rsp+40h]
 lea rdx,[rsp+44h]
 call qword ptr [__imp_ProcessIdToSessionId]
 test eax,eax
 jz finish
 call qword ptr [__imp_GetCurrentProcessId]
 mov ecx,eax
 lea rdx,[rsp+48h]
 call qword ptr [__imp_ProcessIdToSessionId]
 test eax,eax
 jz finish
 mov eax,[rsp+44h]
 cmp eax,[rsp+48h]
 jne finish
 mov dword ptr [rsp+4ch],32768
 mov rcx,rbx
 xor edx,edx
 lea r8,[rdi+10000h]
 lea r9,[rsp+4ch]
 call qword ptr [__imp_QueryFullProcessImageNameW]
 test eax,eax
 jz finish
 mov rcx,rdi
 mov edx,-1
 lea r8,[rdi+10000h]
 mov r9d,[rsp+4ch]
 mov dword ptr [rsp+20h],1
 call qword ptr [__imp_CompareStringOrdinal]
 cmp eax,2 ; CSTR_EQUAL
 jne finish
 call qword ptr [__imp_GetCurrentProcess]
 mov rcx,rax
 mov edx,8 ; TOKEN_QUERY
 lea r8,[rsp+50h]
 call qword ptr [__imp_OpenProcessToken]
 test eax,eax
 jz finish
 mov r14,[rsp+50h]
 mov rcx,r14
 mov edx,1 ; TokenUser
 lea r8,[rdi+20000h]
 mov r9d,200h
 lea rax,[rsp+64h]
 mov [rsp+20h],rax
 call qword ptr [__imp_GetTokenInformation]
 mov [rsp+68h],eax
 mov rcx,r14
 call qword ptr [__imp_CloseHandle]
 xor r14d,r14d
 cmp dword ptr [rsp+68h],0
 je finish
 mov rcx,rbx
 mov edx,8
 lea r8,[rsp+50h]
 call qword ptr [__imp_OpenProcessToken]
 test eax,eax
 jz finish
 mov r14,[rsp+50h]
 mov rcx,r14
 mov edx,1
 lea r8,[rdi+20200h]
 mov r9d,200h
 lea rax,[rsp+64h]
 mov [rsp+20h],rax
 call qword ptr [__imp_GetTokenInformation]
 test eax,eax
 jz finish
 mov rcx,[rdi+20000h]
 mov rdx,[rdi+20200h]
 call qword ptr [__imp_EqualSid]
 test eax,eax
 jz finish
 mov rcx,rbx
 xor edx,edx
 call qword ptr [__imp_WaitForSingleObject]
 cmp eax,258
 jne finish
 mov rcx,r15
 call qword ptr [__imp_IsWindow]
 test eax,eax
 jz finish
 mov rcx,r15
 lea rdx,[rsp+60h]
 call qword ptr [__imp_GetWindowThreadProcessId]
 test eax,eax
 jz finish
 mov eax,[rsp+60h]
 cmp eax,[rsp+40h]
 jne finish
 mov rcx,r15
 mov edx,8051h
 mov r8,r12
 mov r9,r13
 call qword ptr [__imp_PostMessageW]
finish:
 test r14,r14
 jz free_process
 mov rcx,r14
 call qword ptr [__imp_CloseHandle]
free_process:
 test rbx,rbx
 jz free_buffer
 mov rcx,rbx
 call qword ptr [__imp_CloseHandle]
free_buffer:
 test rdi,rdi
 jz free_args
 mov rcx,rdi
 call qword ptr [__imp_LocalFree]
free_args:
 test rsi,rsi
 jz exit
 mov rcx,rsi
 call qword ptr [__imp_LocalFree]
exit:
 xor ecx,ecx
 call qword ptr [__imp_ExitProcess]
 add rsp,80h
 pop r15
 pop r14
 pop r13
 pop r12
 pop rdi
 pop rsi
 pop rbx
 ret
EntryPoint ENDP
END
